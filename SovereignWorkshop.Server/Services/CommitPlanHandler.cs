using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services;

public class CommitPlanHandler
{
    readonly ILLMClient _llmClient;
    readonly ILogger<CommitPlanHandler> _logger;

    public CommitPlanHandler(ILLMClient llmClient, ILogger<CommitPlanHandler> logger)
    {
        _llmClient = llmClient;
        _logger = logger;
    }

    public async Task<DraftPlanResult> DraftPlanAsync(
        IEnumerable<ServerMessage>? conversationHistory = null,
        CancellationToken ct = default)
    {
        var systemPrompt = @"You are the Strategist. Summarize our architectural plan into a clean, well-structured markdown document.

Include:
- Master Objective (one sentence describing what we're building)
- Target Project (project name or path)
- Key Architectural Decisions and rationale
- Proposed Milestones with descriptions
- Files that will be affected (File Scopes)
- Known Risks and Open Questions

Format as clean markdown with headings, lists, and code references. Do NOT output JSON.";

        var history = new List<LLMMessage>
        {
            new LLMMessage
            {
                Role = "system",
                Content = systemPrompt
            }
        };

        if (conversationHistory != null)
        {
            foreach (var msg in conversationHistory
                .Where(m => m.IsForModel)
                .Select(m => new LLMMessage
                {
                    Role = MessageMapper.ToLlmRole(m.SemanticRole),
                    Content = string.Join("\n", m.Contents.Select(c => c.Text ?? string.Empty).Where(t => !string.IsNullOrWhiteSpace(t)))
                })
                .Where(m => m.Content is string s && !string.IsNullOrEmpty(s)))
            {
                history.Add(msg);
            }
        }

        history.Add(new LLMMessage
        {
            Role = "user",
            Content = "Summarize our architectural plan as a clean markdown document."
        });

        var request = new LLMRequest
        {
            History = history,
            ModelSettings = new ModelSettings
            {
                Prompt = new PromptSettings
                {
                    SlotId = 0,
                    Temperature = 0.3f,
                    TopP = 0.9f,
                    TopK = 20,
                    MaxTokens = 4096,
                    Thinking = false
                }
            }
        };

        LLMResponse response;
        try
        {
            response = await _llmClient.GetResponseAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CommitPlanHandler: Draft plan generation failed");
            return new DraftPlanResult(
                success: false,
                error: $"Draft plan generation failed: {ex.Message}",
                draftPath: null);
        }

        var content = response.Content?.Trim() ?? string.Empty;

        // Strip markdown code fences if the model wrapped the whole thing in them
        content = StripCodeFences(content);

        var outputPath = Path.Combine(Directory.GetCurrentDirectory(), "active_plan_draft.md");
        await File.WriteAllTextAsync(outputPath, content, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "CommitPlanHandler: draft plan written to {Path}. {Length} chars.",
            outputPath, content.Length);

        return new DraftPlanResult(
            success: true,
            error: null,
            draftPath: outputPath);
    }

    public async Task<CommitPlanResult> ExtractBlueprintAsync(
        IEnumerable<ServerMessage>? conversationHistory = null,
        CancellationToken ct = default)
    {
        var systemPrompt = @"You are the Strategist. Extract your current architectural plan into a structured execution blueprint.

Output ONLY a valid JSON object matching this schema. Do NOT include markdown code fences or any prose outside the JSON:

{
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
}

Rules:
- Decompose each milestone into the smallest possible atomic steps.
- Each step should target 1-3 specific files.
- Each step should have a clear verification constraint (e.g. ""dotnet build succeeds"", ""compiler resolves reference to X"").
- FileScopes should list all files that will be read or modified.
- Order milestones and steps sequentially as they should be executed.";

        var history = new List<LLMMessage>
        {
            new LLMMessage
            {
                Role = "system",
                Content = systemPrompt
            }
        };

        if (conversationHistory != null)
        {
            foreach (var msg in conversationHistory
                .Where(m => m.IsForModel)
                .Select(m => new LLMMessage
                {
                    Role = MessageMapper.ToLlmRole(m.SemanticRole),
                    Content = string.Join("\n", m.Contents.Select(c => c.Text ?? string.Empty).Where(t => !string.IsNullOrWhiteSpace(t)))
                })
                .Where(m => m.Content is string s && !string.IsNullOrEmpty(s)))
            {
                history.Add(msg);
            }
        }

        history.Add(new LLMMessage
        {
            Role = "user",
            Content = "Extract the execution blueprint from our conversation. Output JSON only."
        });

        var request = new LLMRequest
        {
            History = history,
            ModelSettings = new ModelSettings
            {
                Prompt = new PromptSettings
                {
                    SlotId = 0,
                    Temperature = 0.1f,
                    TopP = 0.9f,
                    TopK = 20,
                    MaxTokens = 4096,
                    Thinking = false
                }
            }
        };

        LLMResponse response;
        try
        {
            response = await _llmClient.GetResponseAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CommitPlanHandler: LLM extraction failed");
            return new CommitPlanResult(
                success: false,
                error: $"LLM extraction failed: {ex.Message}",
                blueprint: null);
        }

        var content = response.Content?.Trim() ?? string.Empty;

        // Strip markdown code fences if present
        content = StripCodeFences(content);

        BlueprintExtraction? extraction;
        try
        {
            extraction = JsonSerializer.Deserialize<BlueprintExtraction>(content);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CommitPlanHandler: JSON parse failed. Raw content: {Content}", content);
            return new CommitPlanResult(
                success: false,
                error: $"Failed to parse blueprint JSON: {ex.Message}",
                blueprint: null);
        }

        if (extraction == null)
        {
            return new CommitPlanResult(
                success: false,
                error: "Extraction returned null.",
                blueprint: null);
        }

        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = extraction.MasterObjective ?? string.Empty,
            TargetProject = extraction.TargetProject ?? string.Empty,
            FileScopes = extraction.FileScopes ?? new List<string>(),
            Milestones = new List<StateMilestone>(),
            IdentifiedBlockers = new List<ActiveBlocker>(),
            IsGrounded = false,
            PreFlightFrictionNotes = new List<string>(),
            ObserverSuggestedAdjustments = new List<string>()
        };

        if (extraction.Milestones != null)
        {
            foreach (var m in extraction.Milestones)
            {
                var milestone = new StateMilestone
                {
                    Order = m.Order,
                    Description = m.Description ?? string.Empty,
                    Status = MilestoneStatus.Pending,
                    ExecutionNotes = string.Empty,
                    Steps = new List<TechnicalStep>()
                };

                if (m.Steps != null)
                {
                    foreach (var s in m.Steps)
                    {
                        milestone.Steps.Add(new TechnicalStep
                        {
                            StepOrder = s.StepOrder,
                            Description = s.Description ?? string.Empty,
                            Status = StepStatus.Pending,
                            TargetFilePaths = s.TargetFilePaths ?? new List<string>(),
                            VerificationConstraint = s.VerificationConstraint ?? string.Empty
                        });
                    }
                }

                blueprint.Milestones.Add(milestone);
            }
        }

        blueprint.Milestones.Sort((a, b) => a.Order.CompareTo(b.Order));
        foreach (var m in blueprint.Milestones)
        {
            m.Steps.Sort((a, b) => a.StepOrder.CompareTo(b.StepOrder));
        }

        // Write to disk
        var outputPath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var json = JsonSerializer.Serialize(blueprint, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(outputPath, json, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "CommitPlanHandler: blueprint {BlueprintId} written to {Path}. {MilestoneCount} milestones, {StepCount} total steps.",
            blueprint.BlueprintId, outputPath,
            blueprint.Milestones.Count,
            blueprint.Milestones.Sum(m => m.Steps.Count));

        return new CommitPlanResult(
            success: true,
            error: null,
            blueprint: blueprint);
    }

    static string StripCodeFences(string content)
    {
        content = content.Trim();

        // Remove ```json ... ``` or ``` ... ```
        if (content.StartsWith("```"))
        {
            var lines = content.Split('\n');
            var result = lines.Skip(1).ToList();
            if (result.Count > 0 && result[^1].Trim() == "```")
            {
                result.RemoveAt(result.Count - 1);
            }
            content = string.Join("\n", result);
        }

        return content.Trim();
    }

    // Intermediate deserialization types
    sealed class BlueprintExtraction
    {
        [JsonPropertyName("MasterObjective")]
        public string? MasterObjective { get; set; }

        [JsonPropertyName("TargetProject")]
        public string? TargetProject { get; set; }

        [JsonPropertyName("FileScopes")]
        public List<string>? FileScopes { get; set; }

        [JsonPropertyName("Milestones")]
        public List<MilestoneExtraction>? Milestones { get; set; }
    }

    sealed class MilestoneExtraction
    {
        [JsonPropertyName("Order")]
        public int Order { get; set; }

        [JsonPropertyName("Description")]
        public string? Description { get; set; }

        [JsonPropertyName("Steps")]
        public List<StepExtraction>? Steps { get; set; }
    }

    sealed class StepExtraction
    {
        [JsonPropertyName("StepOrder")]
        public int StepOrder { get; set; }

        [JsonPropertyName("Description")]
        public string? Description { get; set; }

        [JsonPropertyName("TargetFilePaths")]
        public List<string>? TargetFilePaths { get; set; }

        [JsonPropertyName("VerificationConstraint")]
        public string? VerificationConstraint { get; set; }
    }
}

public record CommitPlanResult(
    bool success,
    string? error,
    ActiveBlueprintState? blueprint);

public record DraftPlanResult(
    bool success,
    string? error,
    string? draftPath);
