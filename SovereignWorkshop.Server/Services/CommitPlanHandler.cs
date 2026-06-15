using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services;

//TODO: Update CommitPlanHandler -> DraftPlanHandler

public class CommitPlanHandler
{
    readonly ILLMClient _llmClient;
    readonly ILogger<CommitPlanHandler> _logger;
    readonly string _workspaceRoot;
    readonly string _workspaceContext;

    public CommitPlanHandler(ILLMClient llmClient, ILogger<CommitPlanHandler> logger, IConfiguration config)
    {
        _llmClient = llmClient;
        _logger = logger;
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
- Known Risks and Open Questions

       Format as clean markdown with headings, lists, and code references. Do NOT output JSON.";

        var history = new List<LLMMessage>
        {
            new LLMMessage
            {
                Role = "system",
                Content = WithWorkspaceContext(systemPrompt)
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

}

public record DraftPlanResult(
    bool success,
    string? error,
    string? draftPath);
