using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services;

public class TabCompletionService
{
    readonly ICommandRouter _router;
    readonly ILogger<TabCompletionService> _logger;

    public TabCompletionService(ICommandRouter router, ILogger<TabCompletionService> logger)
    {
        _router = router;
        _logger = logger;
    }

    public string? GetCompletion(string input)
    {
        var trimmed = input.TrimStart();

        if (!trimmed.StartsWith("/"))
        {
            return null;
        }

        var commands = _router.GetCommandNames();
        var matches = commands
            .Where(c => c.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
        {
            _logger.LogDebug("TabCompletion: unique match '{Match}' for input '{Input}'", matches[0], input);
            return matches[0];
        }

        if (matches.Count > 1)
        {
            var common = GetCommonPrefix(matches);
            if (!string.IsNullOrEmpty(common) && common.Length > trimmed.Length)
            {
                _logger.LogDebug("TabCompletion: common prefix '{Prefix}' for {Count} matches", common, matches.Count);
                return common;
            }
        }

        return null;
    }

    static string? GetCommonPrefix(IEnumerable<string> strings)
    {
        var list = strings.ToList();
        if (list.Count == 0)
        {
            return null;
        }

        var first = list[0];
        for (var i = 0; i < first.Length; i++)
        {
            var c = first[i];
            foreach (var s in list.Skip(1))
            {
                if (i >= s.Length || s[i] != c)
                {
                    return first.Substring(0, i);
                }
            }
        }

        return first;
    }
}
