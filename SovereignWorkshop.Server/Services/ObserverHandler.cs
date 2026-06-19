using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Services;

namespace SovereignWorkshop.Server.Services;

public class ObserverHandler : IObserverHandler
{
    private readonly ISlotStateManager _slotStateManager;
    private readonly AgenticExecutor _agenticExecutor;
    private readonly CompilerErrorClassifier _errorClassifier;
    private readonly ILogger<ObserverHandler> _logger;
    private readonly string _snapshotDir;
    private readonly string _workspaceRoot;
    private readonly string _workspaceContext;
    private const int ExplorerSlotId = 0;

    // Grep fallback patterns for dirty files (compiled + multiline)
    private static readonly Regex ClassPattern = new(
        @"^\s*(?:public|private|internal|protected)\s+(?:static\s+)?(?:abstract\s+)?(?:partial\s+)?class\s+(\w+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex InterfacePattern = new(
        @"^\s*(?:public|internal)\s+interface\s+(\w+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex MethodPattern = new(
        @"^\s*(?:public|private|internal|protected)\s+(?:async\s+)?(?:override\s+)?(?:virtual\s+)?(?:Task<\w+>|void|string|int|bool|Task)\s+(\w+)\s*\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public ObserverHandler(
        ISlotStateManager slotStateManager,
        AgenticExecutor agenticExecutor,
        CompilerErrorClassifier errorClassifier,
        ILogger<ObserverHandler> logger,
        IConfiguration config)
    {
        _slotStateManager = slotStateManager ?? throw new ArgumentNullException(nameof(slotStateManager));
        _agenticExecutor = agenticExecutor ?? throw new ArgumentNullException(nameof(agenticExecutor));
        _errorClassifier = errorClassifier ?? throw new ArgumentNullException(nameof(errorClassifier));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _snapshotDir = config.GetValue<string>("LlamaServer:Local:SlotSavePath")
            ?? Path.Combine(Directory.GetCurrentDirectory(), "slot-snapshots");
        _workspaceRoot = config["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _workspaceContext = LoadWorkspaceContext(_workspaceRoot);
    }

    static string LoadWorkspaceContext(string workspaceRoot)
    {
        try
        {
            var agentsPath = Path.Combine(workspaceRoot, "AGENTS.md");
            if (File.Exists(agentsPath))
                return File.ReadAllText(agentsPath).Trim();
        }
        catch
        {
            // Non-fatal: workspace context is optional
        }
        return string.Empty;
    }

    string WithWorkspaceContext(string prompt)
    {
        var header = $"You have access to the workspace at: {_workspaceRoot}\nWhen using tools, prefer absolute paths or paths relative to the workspace root.\n";
        if (_workspaceContext.Length == 0) return header + prompt;
        return $@"{header}<workspace_context>
{_workspaceContext}
</workspace_context>

{prompt}";
    }

    public async Task<FinalizePlanResult> FinalizePlanAsync(
        string draftMarkdown,
        Dictionary<string, Func<string, CancellationToken, Task<string>>> builtInTools,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(draftMarkdown))
        {
            return new FinalizePlanResult(false, "Draft markdown is empty.", null);
        }

        try
        {
            _logger.LogInformation("ObserverHandler: starting plan finalization");

            var blueprintSchema = @"{
  ""MasterObjective"": ""One sentence describing what we're building"",
  ""TargetProject"": ""Project name or path"",
  ""FileScopes"": [""relative/path/to/file1.cs"", ""relative/path/to/file2.cs""],
  ""Milestones"": [
    {
      ""Order"": 1,
      ""Description"": ""What this milestone accomplishes"",
      ""Steps"": [
        {
          ""StepOrder"": 1,
          ""Description"": ""Atomic action to take"",
          ""TargetFilePaths"": [""path/to/file.cs""],
          ""VerificationConstraint"": ""How to verify this step is correct""
        }
      ]
    }
  ]
}";

            var systemPrompt = $@"You are the Observer. You have been given a draft architectural plan in markdown. Your job is to ground this plan against the actual codebase and produce a structured execution blueprint.

Tool usage guidelines:
- For quick lookups (1-3 tool calls), use glob, grep, and read_file directly.
- For complex investigations requiring extensive codebase exploration across many files or understanding complex flows, use explore_codebase with a descriptive query. The explorer will return synthesized findings without polluting your context.
- Ask the user clarifying questions using ask_question when the plan has ambiguities or requires a decision.
- Do not stop until you have grounded all milestones in the blueprint against actual file paths and structures.

After grounding, output ONLY valid JSON matching this exact schema. Do NOT include markdown code fences or prose:

{blueprintSchema}

Rules:
- Decompose each milestone into the smallest possible atomic steps
- Each step should target 1-3 specific files
- Each step should have a clear verification constraint
- FileScopes should list all files that will be read or modified
- Order milestones and steps sequentially as they should be executed";

            var userPrompt = $@"Here is the draft plan to ground:

---
{draftMarkdown}
---

Ground this plan against the actual codebase. Use glob, grep, and read_file for targeted lookups. Use explore_codebase for broader investigations. If anything is unclear, ask the user. When done, output ONLY valid JSON matching the blueprint schema.";

            var toolNames = new[] { "glob", "grep", "read_file", "explore_codebase", "ask_question" };

            var agenticResult = await _agenticExecutor.ExecuteAsync(
                prompt: userPrompt,
                systemInstruction: WithWorkspaceContext(systemPrompt),
                slotId: ExplorerSlotId,
                toolNames: toolNames,
                maxIterations: 25,
                ct: ct,
                builtInTools: builtInTools).ConfigureAwait(false);

            if (agenticResult.HitMaxIterations)
            {
                _logger.LogWarning("ObserverHandler: finalize plan hit max iterations");
            }

            var content = agenticResult.Content.Trim();
            content = StripCodeFences(content);

            var blueprint = ParseBlueprintFromJson(content);
            if (blueprint == null)
            {
                return new FinalizePlanResult(
                    false,
                    $"Failed to parse blueprint JSON from Observer. Raw content: {content.Substring(0, Math.Min(500, content.Length))}",
                    null);
            }

            blueprint.IsGrounded = true;

            await WriteBlueprintStateAsync(blueprint).ConfigureAwait(false);

            _logger.LogInformation("ObserverHandler: plan finalization complete. Blueprint {BlueprintId}. {MilestoneCount} milestones, {StepCount} steps.",
                blueprint.BlueprintId, blueprint.Milestones.Count, blueprint.Milestones.Sum(m => m.Steps.Count));

            return new FinalizePlanResult(
                Success: true,
                Error: null,
                Blueprint: blueprint);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ObserverHandler: plan finalization failed");
            return new FinalizePlanResult(
                Success: false,
                Error: ex.Message,
                Blueprint: null);
        }
    }

    public async Task SavePrimaryContextAsync(Guid blueprintId, CancellationToken ct = default)
    {
        var filename = $"observer_primary_{blueprintId}.bin";
        await _slotStateManager.SaveSlotStateAsync(ExplorerSlotId, filename, ct).ConfigureAwait(false);
    }

    public async Task RestorePrimaryContextAsync(Guid blueprintId, CancellationToken ct = default)
    {
        var filename = $"observer_primary_{blueprintId}.bin";
        await _slotStateManager.LoadSlotStateAsync(ExplorerSlotId, filename, ct).ConfigureAwait(false);
    }

    public async Task<ExplorerResult?> RunExplorerAsync(string query, string[]? toolNames, CancellationToken ct = default)
    {
        var snapshotFilename = $"explorer_transient_{Guid.NewGuid():N}.bin";

        try
        {
            // 1. Save current Slot 0 context
            await _slotStateManager.SaveSlotStateAsync(ExplorerSlotId, snapshotFilename, ct).ConfigureAwait(false);

            // 2. Clear slot for transient exploration
            await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);

            // 3. Run exploration via AgenticExecutor
            var explorerSystemPrompt = @"You are a precise, read-only codebase explorer. 
Utilize your Roslyn AST, grep, and directory tools to locate the target symbols, and output structural 
metadata strictly in the defined JSON format. Do not write natural language summaries or 
code implementation details.

Output this exact JSON schema:
{
  ""target_symbol"": ""the symbol searched for"",
  ""resolved_path"": ""relative/path/to/file.cs"",
  ""declaration"": ""full declaration string"",
  ""dependencies"": [
    { ""name"": ""dependency"", ""resolution"": ""resolved/path.cs"" }
  ],
  ""signatures"": [""method signature 1"", ""method signature 2""]
}";

            var result = await _agenticExecutor.ExecuteAsync(
                prompt: query,
                systemInstruction: WithWorkspaceContext(explorerSystemPrompt),
                slotId: ExplorerSlotId,
                toolNames: toolNames,
                maxIterations: 8,
                ct: ct).ConfigureAwait(false);

            if (result.HitMaxIterations)
            {
                _logger.LogWarning("ObserverHandler: explorer hit max iterations for query: {Query}", query);
            }

            // 4. Parse structured JSON from result
            var explorerResult = ParseExplorerResult(result.Content);

            // 5. Wipe transient state
            await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);

            // 6. Restore primary context (this is handled externally via SavePrimaryContextAsync/RestorePrimaryContextAsync)
            // The caller manages the primary snapshot.

            return explorerResult;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ObserverHandler: explorer failed for query: {Query}", query);

            // Attempt restore on failure
            try
            {
                await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort reset
            }

            return null;
        }
        finally
        {
            // Clean up transient snapshot file (llama-server manages its own files)
        }
    }

    /// <summary>
    /// Delegates a codebase exploration task to a transient explorer session.
    /// Saves Observer state, resets slot, runs explorer, restores Observer state.
    /// Returns synthesized natural-language findings.
    /// </summary>
    public async Task<ExploreCodebaseResult> ExploreCodebaseAsync(string query, CancellationToken ct = default)
    {
        var snapshotFilename = $"observer_exploration_{Guid.NewGuid():N}.bin";

        try
        {
            _logger.LogInformation("ObserverHandler: delegating exploration to transient session. Query: {Query}", query);

            // 1. Save current Observer state
            await _slotStateManager.SaveSlotStateAsync(ExplorerSlotId, snapshotFilename, ct).ConfigureAwait(false);

            // 2. Clear slot for transient exploration
            await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);

            // 3. Run exploration via AgenticExecutor with natural-language findings prompt
            var explorerSystemPrompt = @"You are a precise codebase explorer. Your job is to investigate the given query thoroughly and return concise, structured findings.

Use your tools to search, read, and analyze the codebase. Focus on:
- File locations and paths
- Class/method signatures and relationships
- Architecture patterns and dependencies
- Current implementation details relevant to the query

Return your findings as concise natural-language bullet points. Include specific file paths and relevant code references. Do NOT output JSON - provide readable findings.";

            var explorerToolNames = new[]
            {
                "glob", "grep", "read_file",
                "get_class_structure", "get_method_definition", "find_implementations"
            };

            var result = await _agenticExecutor.ExecuteAsync(
                prompt: query,
                systemInstruction: WithWorkspaceContext(explorerSystemPrompt),
                slotId: ExplorerSlotId,
                toolNames: explorerToolNames,
                maxIterations: 15,
                ct: ct).ConfigureAwait(false);

            if (result.HitMaxIterations)
            {
                _logger.LogWarning("ObserverHandler: explorer hit max iterations for query: {Query}", query);
            }

            // 4. Wipe transient state
            await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);

            // 5. Restore primary Observer context
            await _slotStateManager.LoadSlotStateAsync(ExplorerSlotId, snapshotFilename, ct).ConfigureAwait(false);

            _logger.LogInformation("ObserverHandler: exploration complete. Findings length: {Len}", result.Content?.Length ?? 0);

            return new ExploreCodebaseResult(
                Findings: result.Content ?? "No findings returned.",
                Iterations: result.Iterations,
                HitMaxIterations: result.HitMaxIterations);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ObserverHandler: explorer failed for query: {Query}", query);

            // Attempt restore on failure
            try
            {
                await _slotStateManager.LoadSlotStateAsync(ExplorerSlotId, snapshotFilename, ct).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort reset
                try
                {
                    await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);
                }
                catch { }
            }

            return new ExploreCodebaseResult(
                Findings: $"Exploration failed: {ex.Message}",
                Iterations: 0,
                HitMaxIterations: false);
        }
    }

    public async Task<PreFlightResult> RunPreFlightGroundingAsync(ActiveBlueprintState blueprint, CancellationToken ct = default)
    {
        if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));

        try
        {
            _logger.LogInformation("ObserverHandler: starting pre-flight grounding for blueprint {BlueprintId}. {FileCount} file scopes, {MilestoneCount} milestones.",
                blueprint.BlueprintId, blueprint.FileScopes.Count, blueprint.Milestones.Count);

            // Build the grounding prompt
            var fileScopeList = string.Join("\n", blueprint.FileScopes.Select((f, i) => $"  {i + 1}. {f}"));

            var milestoneList = string.Join("\n\n", blueprint.Milestones.Select(m =>
                {
                    var stepsText = m.Steps.Count > 0
                        ? "\n  Steps:\n" + string.Join("\n", m.Steps.Select(s =>
                        {
                            var files = string.Join(", ", s.TargetFilePaths);
                            return $"    {s.StepOrder}. {s.Description} (targets: {files})";
                        }))
                        : "";
                    return $"Milestone {m.Order}: {m.Description}" + stepsText;
                }));

            // Dirty files: use grep fallback for these
            var dirtyFileSection = blueprint.DirtyFiles.Count > 0
                ? $"\nDirty Files (uncompiled, use grep + glob instead of AST tools):\n{string.Join("\n", blueprint.DirtyFiles.Select(f => $"  - {f}"))}"
                : "";

            var groundingPrompt = $@"Perform a pre-flight grounding check on this execution blueprint.

Master Objective: {blueprint.MasterObjective}
Target Project: {blueprint.TargetProject}

File Scopes to inspect:
{fileScopeList}{dirtyFileSection}

Proposed Milestones:
{milestoneList}

Instructions:
1. Use get_class_structure and get_method_definition to inspect each file in FileScopes.
2. For files listed as Dirty Files, use grep_file with regex instead of AST tools (they may contain syntax errors).
3. Cross-reference the proposed steps against the live code structure.
4. Identify compiler risks, breaking interface changes, or logical contradictions.
5. Decompose any high-level steps into atomic technical steps if needed.
6. Output a structured JSON with:
   - frictionNotes: array of strings describing issues found
   - suggestedAdjustments: array of strings with proposed fixes
   - refinedSteps: array of milestone refinements (only if decomposition changed)

Output ONLY valid JSON. No prose, no markdown fences.";

            // Save primary context before grounding
            await SavePrimaryContextAsync(blueprint.BlueprintId, ct).ConfigureAwait(false);

            // Run grounding on Slot 1
            var astToolNames = new[] { "get_class_structure", "get_method_definition", "find_implementations", "read_file", "grep", "glob" };

            var systemPrompt = @"You are the Loop Inspector. You have been given a proposed architectural change strategy 
and a list of target files. Use your Roslyn AST tools to inspect these files on disk. 
Identify any immediate compiler risks, breaking interface changes, or logical contradictions 
between the proposed plan and the live code. Decompose each milestone into atomic technical 
steps. Output a structured JSON with frictionNotes, suggestedAdjustments, and refinedSteps.";

            var agenticResult = await _agenticExecutor.ExecuteAsync(
                prompt: groundingPrompt,
                systemInstruction: WithWorkspaceContext(systemPrompt),
                slotId: ExplorerSlotId,
                toolNames: astToolNames,
                maxIterations: 15,
                ct: ct).ConfigureAwait(false);

            if (agenticResult.HitMaxIterations)
            {
                _logger.LogWarning("ObserverHandler: pre-flight grounding hit max iterations for blueprint {BlueprintId}", blueprint.BlueprintId);
            }

            // Parse grounding result
            var groundingContent = agenticResult.Content.Trim();
            groundingContent = StripCodeFences(groundingContent);

            ParseGroundingResult(groundingContent, blueprint);

            // Restore primary context after grounding
            await RestorePrimaryContextAsync(blueprint.BlueprintId, ct).ConfigureAwait(false);

            // Write updated state to disk
            await WriteBlueprintStateAsync(blueprint).ConfigureAwait(false);

            _logger.LogInformation("ObserverHandler: pre-flight grounding complete for blueprint {BlueprintId}. {FrictionCount} friction notes, {AdjustmentCount} adjustments.",
                blueprint.BlueprintId, blueprint.PreFlightFrictionNotes.Count, blueprint.ObserverSuggestedAdjustments.Count);

            return new PreFlightResult(
                Success: true,
                Error: null,
                GroundedBlueprint: blueprint);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ObserverHandler: pre-flight grounding failed for blueprint {BlueprintId}", blueprint.BlueprintId);
            return new PreFlightResult(
                Success: false,
                Error: ex.Message,
                GroundedBlueprint: blueprint);
        }
    }

    // --- Error Analysis (hybrid: heuristic + LLM escalation) ---

    public async Task<ErrorAnalysisResult> AnalyzeErrorsAsync(
        ActiveBlueprintState blueprint,
        List<CompilerError> errors,
        CancellationToken ct = default)
    {
        if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));
        if (errors == null || errors.Count == 0)
        {
            return new ErrorAnalysisResult
            {
                Classification = ErrorClassification.Unknown,
                SuggestedStrategy = "No errors to analyze.",
                Confidence = 1f
            };
        }

        // Step 1: Heuristic pass
        var heuristicResult = _errorClassifier.Classify(errors);

        if (heuristicResult.Classification == ErrorClassification.Tactical && heuristicResult.Confidence >= 0.85f)
        {
            _logger.LogInformation("ObserverHandler: heuristic classified errors as Tactical (confidence {Confidence}). Strategy: {Strategy}",
                heuristicResult.Confidence, heuristicResult.SuggestedStrategy);
            return heuristicResult;
        }

        if (heuristicResult.Classification == ErrorClassification.Structural)
        {
            _logger.LogInformation("ObserverHandler: heuristic detected Structural errors. Escalating to LLM.");
        }
        else
        {
            _logger.LogInformation("ObserverHandler: heuristic confidence too low ({Confidence}). Escalating to LLM.",
                heuristicResult.Confidence);
        }

        // Step 2: LLM escalation
        return await AnalyzeErrorsWithLLMAsync(blueprint, errors, heuristicResult, ct).ConfigureAwait(false);
    }

    async Task<ErrorAnalysisResult> AnalyzeErrorsWithLLMAsync(
        ActiveBlueprintState blueprint,
        List<CompilerError> errors,
        ErrorAnalysisResult heuristicFallback,
        CancellationToken ct)
    {
        var snapshotFilename = $"error_analysis_{Guid.NewGuid():N}.bin";

        try
        {
            // Save current Slot 1 context
            await _slotStateManager.SaveSlotStateAsync(ExplorerSlotId, snapshotFilename, ct).ConfigureAwait(false);

            // Clear slot for transient analysis
            await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);

            // Build error context
            var errorText = string.Join("\n", errors.Select(e =>
                $"{e.FilePath}({e.Line},{e.Column}): {e.Severity} {e.ErrorCode}: {e.Message}"));

            var affectedFiles = errors
                .Select(e => e.FilePath)
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct()
                .Take(5)
                .ToList();

            var fileInspectionHints = affectedFiles.Count > 0
                ? $"\n\nInspect these files with AST tools if needed:\n{string.Join("\n", affectedFiles.Select(f => $"  - {f}"))}"
                : "";

            var analysisPrompt = $@"Analyze these compiler errors and classify them.

Errors:
{errorText}

Master Objective: {blueprint.MasterObjective}
Current Step Notes: {blueprint.CurrentStepNotes}
{fileInspectionHints}

Classify the errors as one of:
- Tactical: Simple syntax, missing using, null reference, type conversion
- Structural: Interface mismatches, inheritance issues, architectural conflicts
- Environmental: Missing packages, configuration issues, external dependencies

Output ONLY valid JSON:
{{
  ""classification"": ""Tactical"" | ""Structural"" | ""Environmental"" | ""Unknown"",
  ""suggestedStrategy"": ""Specific fix instructions"",
  ""affectedFiles"": [""file1.cs"", ""file2.cs""],
  ""confidence"": 0.0 to 1.0,
  ""llmNotes"": ""Any additional context about the error pattern""
}}";

            var systemPrompt = @"You are the Error Analyst. Analyze compiler errors and classify them precisely.
Use AST tools to inspect files if the error requires structural context. 
Output ONLY valid JSON matching the schema. No prose, no markdown fences.";

            var astToolNames = new[] { "get_class_structure", "get_method_definition", "find_implementations", "read_file", "grep", "glob" };

            var agenticResult = await _agenticExecutor.ExecuteAsync(
                prompt: analysisPrompt,
                systemInstruction: WithWorkspaceContext(systemPrompt),
                slotId: ExplorerSlotId,
                toolNames: astToolNames,
                maxIterations: 10,
                ct: ct).ConfigureAwait(false);

            // Parse result
            var analysisContent = agenticResult.Content.Trim();
            analysisContent = StripCodeFences(analysisContent);

            var result = ParseErrorAnalysisResult(analysisContent);

            result.EscalatedToLLM = true;

            // Wipe transient state
            await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ObserverHandler: LLM error analysis failed. Returning heuristic fallback.");
            try
            {
                await _slotStateManager.ResetSlotAsync(ExplorerSlotId, ct).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort
            }
            return heuristicFallback;
        }
    }

    // --- Observer Chat (terminal-local conversational mode) ---

    public async Task<ObserverChatResult> ChatWithObserverAsync(
        string userMessage,
        List<string>? conversationHistory,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return new ObserverChatResult("Please provide a message.", 0, false);
        }

        try
        {
            _logger.LogInformation("ObserverHandler: direct chat query. History turns: {Count}", conversationHistory?.Count ?? 0);

            var systemPrompt = @"You are the Observer — a senior technical advisor with deep knowledge of this codebase.
You help the operator reason through architectural decisions, investigate issues, and plan changes.

Tool usage guidelines:
- For quick lookups (1-3 tool calls), use glob, grep, and read_file directly.
- For complex investigations requiring extensive codebase exploration across many files or understanding complex flows, use explore_codebase with a descriptive query.
- Be concise but thorough. Reference specific file paths and code when relevant.
- If the operator asks a follow-up, use the conversation context to provide a coherent response.";

            // Convert string-based conversation history into structured LLM messages
            List<LLMMessage>? previousMessages = null;
            if (conversationHistory != null && conversationHistory.Count > 0)
            {
                previousMessages = new List<LLMMessage>();
                foreach (var line in conversationHistory)
                {
                    if (line.StartsWith("User: ", StringComparison.Ordinal))
                    {
                        previousMessages.Add(new LLMMessage
                        {
                            Role = "user",
                            Content = line.Substring(6)
                        });
                    }
                    else if (line.StartsWith("Observer: ", StringComparison.Ordinal))
                    {
                        previousMessages.Add(new LLMMessage
                        {
                            Role = "assistant",
                            Content = line.Substring(10)
                        });
                    }
                }
            }

            var toolNames = new[] { "glob", "grep", "read_file", "explore_codebase" };

            var agenticResult = await _agenticExecutor.ExecuteAsync(
                prompt: userMessage,
                systemInstruction: WithWorkspaceContext(systemPrompt),
                slotId: ExplorerSlotId,
                toolNames: toolNames,
                maxIterations: 15,
                ct: ct,
                previousMessages: previousMessages).ConfigureAwait(false);

            if (agenticResult.HitMaxIterations)
            {
                _logger.LogWarning("ObserverHandler: direct chat hit max iterations");
            }

            return new ObserverChatResult(
                Response: agenticResult.Content ?? "No response.",
                Iterations: agenticResult.Iterations,
                HitMaxIterations: agenticResult.HitMaxIterations);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ObserverHandler: direct chat failed");
            return new ObserverChatResult($"Chat failed: {ex.Message}", 0, false);
        }
    }

    static ErrorAnalysisResult ParseErrorAnalysisResult(string jsonContent)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            var root = doc.RootElement;

            var classification = ErrorClassification.Unknown;
            if (root.TryGetProperty("classification", out var clsProp))
            {
                var clsStr = clsProp.GetString();
                _ = Enum.TryParse(clsStr, ignoreCase: true, out classification);
            }

            var strategy = root.TryGetProperty("suggestedStrategy", out var sProp)
                ? sProp.GetString() ?? string.Empty
                : string.Empty;

            var affectedFiles = new List<string>();
            if (root.TryGetProperty("affectedFiles", out var afProp) && afProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in afProp.EnumerateArray())
                {
                    var file = item.GetString();
                    if (!string.IsNullOrEmpty(file))
                        affectedFiles.Add(file);
                }
            }

            float confidence = root.TryGetProperty("confidence", out var cProp) ? (float)cProp.GetDouble() : 0f;
            var llmNotes = root.TryGetProperty("llmNotes", out var nProp) ? nProp.GetString() : null;

            return new ErrorAnalysisResult
            {
                Classification = classification,
                SuggestedStrategy = strategy,
                AffectedFiles = affectedFiles,
                Confidence = confidence,
                EscalatedToLLM = true,
                LLMNotes = llmNotes
            };
        }
        catch
        {
            return new ErrorAnalysisResult
            {
                Classification = ErrorClassification.Unknown,
                SuggestedStrategy = "Failed to parse LLM analysis. Use heuristic fallback.",
                Confidence = 0f
            };
        }
    }

    // --- Grep fallback for dirty files ---

    public string? ExtractClassStructureFallback(string fileContent)
    {
        var classes = ClassPattern.Matches(fileContent);
        var interfaces = InterfacePattern.Matches(fileContent);
        var methods = MethodPattern.Matches(fileContent);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("// Grep fallback (dirty file)");

        foreach (Match m in classes)
        {
            sb.AppendLine($"class {m.Groups[1].Value}");
        }
        foreach (Match m in interfaces)
        {
            sb.AppendLine($"interface {m.Groups[1].Value}");
        }
        foreach (Match m in methods)
        {
            sb.AppendLine($"  method {m.Groups[1].Value}()");
        }

        return sb.ToString();
    }

    // --- Private helpers ---

    static ExplorerResult? ParseExplorerResult(string content)
    {
        var trimmed = StripCodeFences(content.Trim());

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;

            var deps = new List<ExplorerDependency>();
            if (root.TryGetProperty("dependencies", out var depsProp) && depsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in depsProp.EnumerateArray())
                {
                    var name = d.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    var resolution = d.TryGetProperty("resolution", out var r) ? r.GetString() ?? string.Empty : string.Empty;
                    deps.Add(new ExplorerDependency(name, resolution));
                }
            }

            var sigs = new List<string>();
            if (root.TryGetProperty("signatures", out var sigsProp) && sigsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sigsProp.EnumerateArray())
                {
                    sigs.Add(s.GetString() ?? string.Empty);
                }
            }

            return new ExplorerResult(
                TargetSymbol: root.TryGetProperty("target_symbol", out var ts) ? ts.GetString() ?? string.Empty : string.Empty,
                ResolvedPath: root.TryGetProperty("resolved_path", out var rp) ? rp.GetString() ?? string.Empty : string.Empty,
                Declaration: root.TryGetProperty("declaration", out var dec) ? dec.GetString() ?? string.Empty : string.Empty,
                Dependencies: deps,
                Signatures: sigs);
        }
        catch
        {
            return null;
        }
    }

    static void ParseGroundingResult(string jsonContent, ActiveBlueprintState blueprint)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            var root = doc.RootElement;

            // Friction notes
            if (root.TryGetProperty("frictionNotes", out var fnProp) && fnProp.ValueKind == JsonValueKind.Array)
            {
                blueprint.PreFlightFrictionNotes.Clear();
                foreach (var item in fnProp.EnumerateArray())
                {
                    var note = item.GetString();
                    if (!string.IsNullOrEmpty(note))
                        blueprint.PreFlightFrictionNotes.Add(note);
                }
            }

            // Suggested adjustments
            if (root.TryGetProperty("suggestedAdjustments", out var saProp) && saProp.ValueKind == JsonValueKind.Array)
            {
                blueprint.ObserverSuggestedAdjustments.Clear();
                foreach (var item in saProp.EnumerateArray())
                {
                    var adj = item.GetString();
                    if (!string.IsNullOrEmpty(adj))
                        blueprint.ObserverSuggestedAdjustments.Add(adj);
                }
            }

            // Refined steps (if decomposition changed)
            if (root.TryGetProperty("refinedSteps", out var rsProp) && rsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var milestoneItem in rsProp.EnumerateArray())
                {
                    if (!milestoneItem.TryGetProperty("milestoneOrder", out var orderProp))
                        continue;

                    int order = orderProp.GetInt32();
                    var milestone = blueprint.Milestones.FirstOrDefault(m => m.Order == order);
                    if (milestone == null)
                        continue;

                    if (milestoneItem.TryGetProperty("steps", out var stepsProp) && stepsProp.ValueKind == JsonValueKind.Array)
                    {
                        milestone.Steps.Clear();
                        int stepOrder = 0;
                        foreach (var stepItem in stepsProp.EnumerateArray())
                        {
                            stepOrder++;
                            var desc = stepItem.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                            var files = new List<string>();
                            if (stepItem.TryGetProperty("targetFilePaths", out var tf) && tf.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var f in tf.EnumerateArray())
                                    files.Add(f.GetString() ?? string.Empty);
                            }
                            var verification = stepItem.TryGetProperty("verificationConstraint", out var vc) ? vc.GetString() ?? string.Empty : string.Empty;

                            milestone.Steps.Add(new TechnicalStep
                            {
                                StepOrder = stepOrder,
                                Description = desc,
                                Status = StepStatus.Pending,
                                TargetFilePaths = files,
                                VerificationConstraint = verification
                            });
                        }
                    }
                }
            }

            blueprint.IsGrounded = true;
        }
        catch
        {
            // If parsing fails, still mark as grounded with empty notes
            blueprint.IsGrounded = true;
        }
    }

    static string StripCodeFences(string content)
    {
        content = content.Trim();

        // Handle ```json ... ``` fences, with optional preamble text before them
        int openFence = content.IndexOf("```");
        if (openFence >= 0)
        {
            // Find start of content after opening fence line
            int newlineAfterOpen = content.IndexOf('\n', openFence);
            if (newlineAfterOpen < 0) newlineAfterOpen = content.Length;
            int contentStart = newlineAfterOpen + 1;

            // Find closing fence (search forward from after opening line)
            int closeFence = content.IndexOf("```", contentStart);
            if (closeFence < 0) closeFence = content.Length;

            // Extract content between fences
            content = content.Substring(contentStart, closeFence - contentStart);
        }
        else
        {
            // No fences — try to find the first { and last } as a fallback
            int firstBrace = content.IndexOf('{');
            int lastBrace = content.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                content = content.Substring(firstBrace, lastBrace - firstBrace + 1);
            }
        }

        return content.Trim();
    }

    static ActiveBlueprintState? ParseBlueprintFromJson(string jsonContent)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            var root = doc.RootElement;

            var masterObjective = root.TryGetProperty("MasterObjective", out var mo) ? mo.GetString() ?? string.Empty : string.Empty;
            var targetProject = root.TryGetProperty("TargetProject", out var tp) ? tp.GetString() ?? string.Empty : string.Empty;

            var fileScopes = new List<string>();
            if (root.TryGetProperty("FileScopes", out var fs) && fs.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in fs.EnumerateArray())
                {
                    var f = item.GetString();
                    if (!string.IsNullOrEmpty(f))
                        fileScopes.Add(f);
                }
            }

            var milestones = new List<StateMilestone>();
            if (root.TryGetProperty("Milestones", out var ms) && ms.ValueKind == JsonValueKind.Array)
            {
                foreach (var milestoneItem in ms.EnumerateArray())
                {
                    int order = milestoneItem.TryGetProperty("Order", out var o) ? o.GetInt32() : 0;
                    var desc = milestoneItem.TryGetProperty("Description", out var d) ? d.GetString() ?? string.Empty : string.Empty;

                    var steps = new List<TechnicalStep>();
                    if (milestoneItem.TryGetProperty("Steps", out var st) && st.ValueKind == JsonValueKind.Array)
                    {
                        int stepOrder = 0;
                        foreach (var stepItem in st.EnumerateArray())
                        {
                            stepOrder++;
                            var stepDesc = stepItem.TryGetProperty("Description", out var sd) ? sd.GetString() ?? string.Empty : string.Empty;
                            var verification = stepItem.TryGetProperty("VerificationConstraint", out var vc) ? vc.GetString() ?? string.Empty : string.Empty;

                            var targetFiles = new List<string>();
                            if (stepItem.TryGetProperty("TargetFilePaths", out var tf) && tf.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var f in tf.EnumerateArray())
                                    targetFiles.Add(f.GetString() ?? string.Empty);
                            }

                            steps.Add(new TechnicalStep
                            {
                                StepOrder = stepOrder,
                                Description = stepDesc,
                                Status = StepStatus.Pending,
                                TargetFilePaths = targetFiles,
                                VerificationConstraint = verification
                            });
                        }
                    }

                    milestones.Add(new StateMilestone
                    {
                        Order = order,
                        Description = desc,
                        Status = MilestoneStatus.Pending,
                        ExecutionNotes = string.Empty,
                        Steps = steps
                    });
                }
            }

            milestones.Sort((a, b) => a.Order.CompareTo(b.Order));
            foreach (var m in milestones)
                m.Steps.Sort((a, b) => a.StepOrder.CompareTo(b.StepOrder));

            return new ActiveBlueprintState
            {
                BlueprintId = Guid.NewGuid(),
                MasterObjective = masterObjective,
                TargetProject = targetProject,
                FileScopes = fileScopes,
                Milestones = milestones,
                IdentifiedBlockers = new List<ActiveBlocker>(),
                IsGrounded = false,
                PreFlightFrictionNotes = new List<string>(),
                ObserverSuggestedAdjustments = new List<string>()
            };
        }
        catch
        {
            return null;
        }
    }

    async Task WriteBlueprintStateAsync(ActiveBlueprintState blueprint)
    {
        var outputPath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var json = JsonSerializer.Serialize(blueprint, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(outputPath, json).ConfigureAwait(false);
    }
}
