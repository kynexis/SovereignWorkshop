using System.Diagnostics;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.Git;

public class GitDiff : IMcpTool
{
    readonly string _workspaceRoot;

    public GitDiff(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "git_diff";

    public string Description =>
        @"Run 'git diff' to show unified diff of all uncommitted changes (modified and new untracked files). Optionally filter by file paths. Returns the standard unified diff format for tracked files, and full file contents for new untracked files prefixed with '## NEW FILE: path'. Use this to review code changes before or after a build.";

    public string Category => "git";

    public Type ArgType => typeof(GitDiffArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var diffArgs = args as GitDiffArgs
            ?? throw new InvalidOperationException("Invalid args type for git_diff");

        var files = diffArgs.Files?.Where(f => !string.IsNullOrWhiteSpace(f)).ToList() ?? new List<string>();
        foreach (var file in files)
        {
            var fullPath = Path.GetFullPath(file);
            if (!McpToolManager.IsWithinWorkspace(fullPath, _workspaceRoot))
            {
                return new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" };
            }
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var outputParts = new System.Collections.Generic.List<string>();

        // 1. Get diff of tracked files
        var diffResult = await RunGitAsync("diff" + (files.Count > 0 ? " -- " + string.Join(" ", files) : ""));
        if (diffResult.Error != null)
            return diffResult;

        var diffOutput = (diffResult.Result as GitDiffResultDto)?.Diff ?? "";
        if (!string.IsNullOrEmpty(diffOutput) && diffOutput != "(no changes)")
        {
            outputParts.Add("=== TRACKED CHANGES ===");
            outputParts.Add(diffOutput);
        }

        // 2. Get untracked files
        var statusResult = await RunGitAsync("status --porcelain");
        if (statusResult.Error != null)
            return statusResult;

        var statusOutput = (statusResult.Result as GitDiffResultDto)?.Diff ?? "";
        var untrackedFiles = ParseUntrackedFiles(statusOutput, files);
        int untrackedCount = 0;

        foreach (var file in untrackedFiles)
        {
            var content = await ReadFileAsync(file);
            if (content != null)
            {
                outputParts.Add($"\n=== NEW FILE: {file} ===");
                outputParts.Add(content);
                untrackedCount++;
            }
        }

        stopwatch.Stop();

        var diffText = outputParts.Count > 0
            ? string.Join("\n", outputParts)
            : "(no changes)";

        int changedFiles = CountChangedFiles(diffOutput);

        return new ToolResponse
        {
            Result = new GitDiffResultDto(
                Diff: diffText,
                Files: changedFiles,
                UntrackedFiles: untrackedCount,
                DurationMs: (int)stopwatch.ElapsedMilliseconds
            )
        };
    }

    static int CountChangedFiles(string diffOutput)
    {
        int count = 0;
        foreach (var line in diffOutput.Split('\n'))
        {
            if (line.StartsWith("+++ b/"))
                count++;
        }
        return count;
    }

    static List<string> ParseUntrackedFiles(string statusOutput, List<string> filterFiles)
    {
        var untracked = new List<string>();
        var lines = statusOutput.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            if (line.StartsWith("?? "))
            {
                var file = line.Substring(3).Trim();
                if (filterFiles.Count == 0 || filterFiles.Any(f => file.StartsWith(f)))
                    untracked.Add(file);
            }
        }

        return untracked;
    }

    async Task<ToolResponse> RunGitAsync(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = _workspaceRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        Process? process = null;
        try
        {
            process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start git process");

            var tasks = new[]
            {
                process.StandardOutput.ReadToEndAsync(),
                process.StandardError.ReadToEndAsync()
            };

            await Task.WhenAll(tasks);

            bool exited = await Task.Run(() => process.WaitForExit(15000));
            if (!exited)
            {
                process.Kill(true);
                return new ToolResponse { Error = "git command timed out after 15 seconds" };
            }

            string stdout = tasks[0].Result.Trim();
            string stderr = tasks[1].Result;

            if (!string.IsNullOrWhiteSpace(stderr) && stderr.Contains("not a git repository"))
                return new ToolResponse { Error = "Not a git repository" };

            if (string.IsNullOrEmpty(stdout))
                stdout = "";

            return new ToolResponse
            {
                Result = new GitDiffResultDto(
                    Diff: stdout,
                    Files: 0,
                    UntrackedFiles: 0,
                    DurationMs: 0
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"git command failed: {ex.Message}" };
        }
        finally
        {
            process?.Dispose();
        }
    }

    async Task<string?> ReadFileAsync(string relativePath)
    {
        var fullPath = Path.Combine(_workspaceRoot, relativePath);
        if (!File.Exists(fullPath))
            return null;

        try
        {
            var size = new FileInfo(fullPath).Length;
            if (size > 500_000)
                return $"(file too large: {size} bytes)";

            return await System.IO.File.ReadAllTextAsync(fullPath);
        }
        catch
        {
            return null;
        }
    }
}
