using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Models.Git;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Services;

public class GenerateCommitMessageService
{
    private readonly GitService _gitService;
    private readonly ILLMClient _llmClient;
    private readonly ILogger<GenerateCommitMessageService> _logger;

    private const int MaxDiffLinesPerFile = 1500;
    private const int TotalDiffCharBudget = 200_000;

    public GenerateCommitMessageService(
        GitService gitService,
        ILLMClient llmClient,
        ILogger<GenerateCommitMessageService> logger)
    {
        _gitService = gitService;
        _llmClient = llmClient;
        _logger = logger;
    }

    public async Task<string> GenerateAsync(List<string> paths, CancellationToken ct = default)
    {
        var recentCommits = _gitService.GetLog(5);
        var repoState = _gitService.GetRepoState();
        var branchName = repoState.CurrentBranch;

        var diffs = new List<string>();
        var totalChars = 0;

        foreach (var path in paths)
        {
            var diff = _gitService.GetDiff(path);
            if (diff == null) continue;

            var unified = BuildUnifiedDiff(path, diff.Status, diff.Original, diff.Modified);
            var lines = unified.Split('\n');

            if (lines.Length > MaxDiffLinesPerFile)
            {
                var truncated = lines[..MaxDiffLinesPerFile];
                truncated = truncated.Append($"// [truncated: {lines.Length - MaxDiffLinesPerFile} more lines]").ToArray();
                unified = string.Join('\n', truncated);
            }

            if (totalChars + unified.Length > TotalDiffCharBudget && diffs.Count > 0)
            {
                diffs.Add($"// [skipped: {path} — budget exceeded]");
                continue;
            }

            diffs.Add(unified);
            totalChars += unified.Length;
        }

        var diffBlock = string.Join('\n', diffs);
        var commitStyle = BuildRecentCommitsSection(recentCommits);

        var systemPrompt = @"You are an expert git assistant. Write a concise commit message based on the provided diff and context.

Rules:
- Subject line: max 160 chars, imperative mood, no period at end
- Use conventional commit style when appropriate (feat:, fix:, chore:, docs:, refactor:, test:, etc.)
- For simple changes the subject line should suffice
- Be comprehensive in relation to the scope. Add a blank line then a bullet list body explaining what and why
- Match the style of recent commits in the repository
- Reference the branch name if it provides meaningful context
- Avoid overly verbose descriptions or unnecessary details";

        var userPrompt = $"""
            Branch: {branchName}

            {commitStyle}
            ---
            Code changes:

            {diffBlock}

            Generate a commit message for these changes. Output only the commit message — no explanation, no quotes, no markdown formatting.
            """;

        var request = new LLMRequest
        {
            History = new List<LLMMessage>
            {
                new() { Role = "system", Content = systemPrompt },
                new() { Role = "user", Content = userPrompt }
            },
            ModelSettings = new ModelSettings
            {
                Prompt = new PromptSettings
                {
                    SlotId = 0,
                    Temperature = 0.5f,
                    TopP = 0.85f,
                    MaxTokens = 512,
                    Thinking = false
                }
            }
        };

        var response = await _llmClient.GetResponseAsync(request, ct).ConfigureAwait(false);
        var content = StripCodeFences(response.Content?.Trim() ?? string.Empty);

        _logger.LogInformation(
            "GenerateCommitMessageService: generated message ({Length} chars) for {Count} files",
            content.Length, paths.Count);

        return content;
    }

    private static string BuildUnifiedDiff(string path, string status, string? original, string? modified)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"diff --git a/{path} b/{path}");

        if (status == "added")
        {
            sb.AppendLine("+++ b/" + path);
            if (modified != null)
            {
                foreach (var line in modified.Split('\n'))
                    sb.AppendLine("+ " + line);
            }
        }
        else if (status == "deleted")
        {
            sb.AppendLine("--- a/" + path);
            if (original != null)
            {
                foreach (var line in original.Split('\n'))
                    sb.AppendLine("- " + line);
            }
        }
        else
        {
            sb.AppendLine("--- a/" + path);
            sb.AppendLine("+++ b/" + path);

            if (original != null && modified != null)
            {
                var origLines = original.Split('\n');
                var modLines = modified.Split('\n');
                var patch = ComputeDiff(origLines, modLines);
                sb.Append(patch);
            }
            else if (modified != null)
            {
                foreach (var line in modified.Split('\n'))
                    sb.AppendLine("+ " + line);
            }
        }

        return sb.ToString();
    }

    private static string ComputeDiff(string[] original, string[] modified)
    {
        var sb = new StringBuilder();
        var origSet = new HashSet<string>(original);
        var modSet = new HashSet<string>(modified);

        var addedOrModified = modified.Where(l => !origSet.Contains(l)).ToList();
        var removedOrModified = original.Where(l => !modSet.Contains(l)).ToList();

        foreach (var line in removedOrModified)
            sb.AppendLine("- " + line);
        foreach (var line in addedOrModified)
            sb.AppendLine("+ " + line);

        return sb.ToString();
    }

    private static string BuildRecentCommitsSection(List<GitCommitEntry> commits)
    {
        if (commits.Count == 0) return "(no recent commits)";

        var lines = commits.Select(c => $"- {c.Message.Split('\n')[0]}");
        return "Recent commits (for style reference):\n" + string.Join('\n', lines);
    }

    private static string StripCodeFences(string content)
    {
        content = content.Trim();
        if (content.StartsWith("```"))
        {
            var lines = content.Split('\n');
            var result = lines.Skip(1).ToList();
            if (result.Count > 0 && result[^1].Trim() == "```")
                result.RemoveAt(result.Count - 1);
            content = string.Join("\n", result);
        }
        return content.Trim();
    }
}
