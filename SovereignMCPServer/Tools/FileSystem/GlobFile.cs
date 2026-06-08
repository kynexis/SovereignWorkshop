using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.FileSystemGlobbing.Abstractions;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.FileSystem;

public class GlobFile : IMcpTool
{
    public string Name => "glob";

    public string Description =>
        @"Find files by glob pattern. Use path to narrow the search and limit to bound results. Returns relative file paths.";

    public Type ArgType => typeof(GlobArgs);

    public const int DefaultLimit = 100;

    public Task<object> ExecuteAsync(object args)
    {
        var globArgs = args as GlobArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(globArgs.Pattern))
            return Task.FromResult<object>(new ToolResponse { Error = "Pattern is required" });

        string searchPath = string.IsNullOrEmpty(globArgs.Path)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(globArgs.Path);

        if (!Directory.Exists(searchPath))
            return Task.FromResult<object>(new ToolResponse { Error = $"Directory not found: {searchPath}" });

        int limit = globArgs.Limit ?? DefaultLimit;

        var matcher = new Matcher(SanitizeComparison());
        matcher.AddInclude(globArgs.Pattern);

        var directoryInfo = new DirectoryInfoWrapper(new DirectoryInfo(searchPath));
        var result = matcher.Execute(directoryInfo);

        var files = result.Files
            .Select(f => f.Path)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        int total = files.Count;
        bool truncated = total >= limit;

        var paged = files.Take(limit).ToArray();

        string outputText = FormatOutput(paged, truncated, limit);

        return Task.FromResult<object>(new ToolResponse
        {
            Result = new
            {
                glob_result = new GlobResult(
                    Paths: paged,
                    Truncated: truncated
                ),
                text = outputText
            }
        });
    }

    static StringComparison SanitizeComparison()
    {
        return OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    }

    static string FormatOutput(string[] paths, bool truncated, int limit)
    {
        List<string> resultLines;

        if (paths.Length == 0)
        {
            resultLines = new List<string> { "No files found" };
            if (truncated)
            {
                resultLines.Add("");
                resultLines.Add($"(Results are truncated: showing first {limit} results. Consider using a more specific path or pattern.)");
            }
            return string.Join("\n", resultLines);
        }

        resultLines = new List<string>(paths);
        if (truncated)
        {
            resultLines.Add("");
            resultLines.Add($"(Results are truncated: showing first {paths.Length} results. Consider using a more specific path or pattern.)");
        }

        return string.Join("\n", resultLines);
    }
}
