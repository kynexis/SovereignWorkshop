using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.FileSystemGlobbing.Abstractions;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.FileSystem;

public class GlobFile : IMcpTool
{
    readonly string _workspaceRoot;

    public GlobFile(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "glob";

    public string Description =>
        @"Find files by glob pattern. Use path to narrow the search and limit to bound results. Returns relative file paths.";

    public string Category => "search";

    public Type ArgType => typeof(GlobArgs);

    public const int DefaultLimit = 50;
    public const int MaxLimit = 10000;

    public Task<object> ExecuteAsync(object args)
    {
        var globArgs = args as GlobArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(globArgs.Pattern))
            return Task.FromResult<object>(new ToolResponse { Error = "Pattern is required" });

        string searchPath = string.IsNullOrEmpty(globArgs.Path)
            ? _workspaceRoot
            : Path.IsPathRooted(globArgs.Path)
                ? Path.GetFullPath(globArgs.Path)
                : Path.GetFullPath(Path.Combine(_workspaceRoot, globArgs.Path));

        if (!McpToolManager.IsWithinWorkspace(searchPath, _workspaceRoot))
            return Task.FromResult<object>(new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" });

        if (!Directory.Exists(searchPath))
            return Task.FromResult<object>(new ToolResponse { Error = $"Directory not found: {searchPath}" });

        int limit = Math.Max(1, (int)Math.Min(globArgs.Limit ?? DefaultLimit, (long)MaxLimit));

        var matcher = new Matcher(SanitizeComparison());
        matcher.AddInclude(globArgs.Pattern);

        var directoryInfo = new DirectoryInfoWrapper(new DirectoryInfo(searchPath));
        var result = matcher.Execute(directoryInfo);

        var files = result.Files
            .Select(f => f.Path)
            .Where(p => !McpToolManager.IsIgnoredPath(p))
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
