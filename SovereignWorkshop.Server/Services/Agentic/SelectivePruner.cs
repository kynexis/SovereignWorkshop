using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Server.Services.Agentic;

public sealed class SelectivePrunerOptions
{
    public int CompactionThresholdTokens { get; set; } = 85_000;
    public int MaxOutputChars { get; set; } = 3_000;
}

public sealed class SelectivePruner : IContextPruner
{
    readonly SelectivePrunerOptions _options;
    readonly ILogger<SelectivePruner> _logger;

    /// <summary>
    /// Matches tool metadata prefix: [tool:{name}|args:{args}]
    /// </summary>
    static readonly Regex ToolMetadataRegex = new(
        @"^\[tool:([^\]]+)\]\r?\n",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public SelectivePruner(
        IOptions<SelectivePrunerOptions> options,
        ILogger<SelectivePruner> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public int EstimateTokens(List<LLMMessage> history)
    {
        if (history == null || history.Count == 0) return 0;

        int totalChars = 0;
        foreach (var msg in history)
        {
            if (msg.Content != null)
            {
                totalChars += msg.Content.ToString()?.Length ?? 0;
            }
        }

        return Math.Max(0, totalChars / 4);
    }

    public int Prune(List<LLMMessage> history, int maxOutputChars)
    {
        if (history == null || history.Count == 0) return 0;

        int prunedCount = 0;
        int effectiveMax = maxOutputChars > 0 ? maxOutputChars : _options.MaxOutputChars;

        for (int i = 0; i < history.Count; i++)
        {
            var msg = history[i];
            if (msg.Role != "tool") continue;

            var content = msg.Content?.ToString();
            if (string.IsNullOrEmpty(content)) continue;

            // Skip already-pruned messages
            if (content.Contains("[Output pruned by context manager")) continue;

            // Extract metadata prefix
            var match = ToolMetadataRegex.Match(content);
            if (!match.Success) continue;

            var metadataPrefix = match.Value;
            var payload = content.Substring(match.Length);

            // Only prune if payload exceeds threshold
            if (payload.Length <= effectiveMax) continue;

            msg.Content = $"{metadataPrefix}[Output pruned by context manager. Re-run tool if full output is needed.]";
            prunedCount++;
        }

        if (prunedCount > 0)
        {
            _logger.LogInformation("SelectivePruner: pruned {PrunedCount} tool output(s) from history (total messages: {HistoryCount})",
                prunedCount, history.Count);
        }

        return prunedCount;
    }
}
