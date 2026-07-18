using System.Diagnostics;
using System.Text.Json;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.FileSystem;

public class GrepFile : IMcpTool
{
    readonly string _workspaceRoot;

    public GrepFile(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "grep";

    public string Description =>
        @"Search file contents using a regex pattern. Use relative path to narrow the search, include to filter files by glob, and limit to bound results. Returns matching file paths, line numbers, and line previews.";

    public string Category => "search";

    public Type ArgType => typeof(GrepArgs);

    public const int DefaultLimit = 50;
    public const int MaxLimit = 10000;

    public Task<object> ExecuteAsync(object args)
    {
        var grepArgs = args as GrepArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(grepArgs.Pattern))
            return Task.FromResult<object>(new ToolResponse { Error = "Pattern is required" });

        string searchPath = string.IsNullOrEmpty(grepArgs.Path)
            ? _workspaceRoot
            : Path.IsPathRooted(grepArgs.Path)
                ? Path.GetFullPath(grepArgs.Path)
                : Path.GetFullPath(Path.Combine(_workspaceRoot, grepArgs.Path));

        if (!McpToolManager.IsWithinWorkspace(searchPath, _workspaceRoot))
            return Task.FromResult<object>(new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" });

        if (!File.Exists(searchPath) && !Directory.Exists(searchPath))
            return Task.FromResult<object>(new ToolResponse { Error = $"Path not found: {searchPath}" });

        int limit = Math.Max(1, (int)Math.Min(grepArgs.Limit ?? DefaultLimit, (long)MaxLimit));

        var psi = new ProcessStartInfo
        {
            FileName = "rg",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.Arguments = $"--json --max-count {limit} {BuildRgArgs(grepArgs, searchPath)}";

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start ripgrep");

        var matches = new List<GrepMatch>();
        string? currentPath = null;

        using (var reader = new StreamReader(process.StandardOutput.BaseStream))
        {
            while (!reader.EndOfStream)
            {
                string? line = reader.ReadLine();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
        
                    // 1. Ripgrep types are ALWAYS strings ("begin", "match", "context", "end", "summary")
                    string type = doc.RootElement.GetProperty("type").GetString() ?? string.Empty;
                    
                    if (type == "begin")
                    {
                        var data = doc.RootElement.GetProperty("data");
                        currentPath = data.GetProperty("path").GetProperty("text").GetString() ?? string.Empty;
                        continue;
                    }

                    // 2. Skip summary, context, or end types; we only care about actual matches
                    if (type != "match")
                        continue;
                    
                    var matchData = doc.RootElement.GetProperty("data");
        
                    // Fallback for path string (ripgrep provides it on "match" events too)
                    currentPath = matchData.GetProperty("path").GetProperty("text").GetString() ?? currentPath;

                    int lineNumber = matchData.GetProperty("line_number").GetInt32();
                    string lineText = matchData.GetProperty("lines").GetProperty("text").GetString() ?? string.Empty;

                    // 3. Clean up line endings and truncate long preview strings
                    lineText = lineText.Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd('\n');
                    if (lineText.Length > 240)
                        lineText = lineText[..240] + "...";

                    matches.Add(new GrepMatch(
                        Path: currentPath!,
                        Line: lineNumber,
                        LineText: lineText
                    ));
                }
                catch
                {
                    // Debugging tip: If things still fail, log `ex.Message` here temporary.
                    // Otherwise, skip unparseable global metadata blocks like "summary".
                }
            }
        }

        int exitCode = 0;
        try
        {
            process.WaitForExit(10000);
            exitCode = process.ExitCode;
        }
        finally
        {
            process.Dispose();
        }

        if (exitCode == 2)
        {
            return Task.FromResult<object>(new ToolResponse
            {
                Error = $"Invalid grep pattern: {grepArgs.Pattern}"
            });
        }

        matches = matches.Where(m => !McpToolManager.IsIgnoredPath(m.Path)).ToList();

        bool truncated = matches.Count >= limit;

        string outputText = FormatOutput(matches.ToArray(), truncated, limit);

        return Task.FromResult<object>(new ToolResponse
        {
            Result = new
            {
                grep_result = new GrepResult(
                    Matches: matches.ToArray(),
                    Truncated: truncated
                ),
                text = outputText
            }
        });
    }

    static string BuildRgArgs(GrepArgs args, string searchPath)
    {
        var parts = new List<string>();

        if (!string.IsNullOrEmpty(args.Include))
            parts.Add($"--glob {JsonSerializer.Serialize(args.Include)}");

        parts.Add(JsonSerializer.Serialize(args.Pattern));
        parts.Add(JsonSerializer.Serialize(searchPath));

        return string.Join(" ", parts);
    }

    static string FormatOutput(GrepMatch[] matches, bool truncated, int limit)
    {
        if (matches.Length == 0)
            return "No matches found";

        var lines = new List<string> { $"Found {matches.Length} matches" };

        string? currentFile = null;
        foreach (var match in matches)
        {
            if (currentFile != match.Path)
            {
                if (currentFile != null)
                    lines.Add("");

                currentFile = match.Path;
                lines.Add($"{match.Path}:");
            }

            lines.Add($"  Line {match.Line}: {match.LineText}");
        }

        if (truncated)
        {
            lines.Add("");
            lines.Add($"(Results are truncated: showing first {matches.Length} matches. Consider using a more specific path or pattern.)");
        }

        return string.Join("\n", lines);
    }
}
