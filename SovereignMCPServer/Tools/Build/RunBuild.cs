using System.Diagnostics;
using System.Text.RegularExpressions;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.Build;

public class RunBuild : IMcpTool
{
    readonly string _workspaceRoot;

    private static readonly Regex ErrorLineRegex = new(
        @"^(.+?)\((\d+),(\d+)\):\s*(error|warning)\s+(\w+)\s*:\s*(.+)$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public RunBuild(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "run_build";

    public string Description =>
        @"Run 'dotnet build' on the workspace or a specific project. Returns structured compiler errors and warnings. Use this to verify code compiles after edits. The build runs in isolation (shared compilation disabled) to prevent file locks.";

    public Type ArgType => typeof(RunBuildArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var buildArgs = args as RunBuildArgs
            ?? throw new InvalidOperationException("Invalid args type for run_build");

        string targetPath = string.IsNullOrWhiteSpace(buildArgs.ProjectPath)
            ? _workspaceRoot
            : Path.GetFullPath(buildArgs.ProjectPath!);

        if (!McpToolManager.IsWithinWorkspace(targetPath, _workspaceRoot))
        {
            return new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" };
        }

        if (!Directory.Exists(targetPath) && !File.Exists(targetPath))
        {
            return new ToolResponse { Error = $"Path not found: {targetPath}" };
        }

        // If it's a file, use its directory
        if (File.Exists(targetPath))
        {
            targetPath = Path.GetDirectoryName(targetPath) ?? targetPath;
        }

        var arguments = "build";
        if (buildArgs.NoRestore == true)
        {
            arguments += " --no-restore";
        }

        // Disable shared compilation to prevent file locks across concurrent builds
        arguments += " /p:UseSharedCompilation=false";

        // Use ErrorsOnly to reduce output noise, but capture all output for parsing
        arguments += " -clp:ErrorsOnly";

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = arguments,
            WorkingDirectory = targetPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Process? process = null;

        try
        {
            process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start dotnet build process");

            var tasks = new[]
            {
                process.StandardOutput.ReadToEndAsync(),
                process.StandardError.ReadToEndAsync()
            };

            await Task.WhenAll(tasks);

            // Wait with timeout (60 seconds max for build)
            bool exited = await Task.Run(() => process.WaitForExit(60000));
            if (!exited)
            {
                process.Kill(true);
                return new ToolResponse
                {
                    Error = $"Build timed out after 60 seconds in {targetPath}"
                };
            }

            stopwatch.Stop();
            int exitCode = process.ExitCode;
            string stdout = tasks[0].Result;
            string stderr = tasks[1].Result;

            var errors = new List<CompilerErrorResult>();
            var warnings = new List<CompilerErrorResult>();

            string combined = stdout + "\n" + stderr;

            foreach (Match match in ErrorLineRegex.Matches(combined))
            {
                var filePath = match.Groups[1].Value.Trim();
                int line = int.TryParse(match.Groups[2].Value, out var l) ? l : 0;
                int column = int.TryParse(match.Groups[3].Value, out var c) ? c : 0;
                var severity = match.Groups[4].Value.Trim();
                var errorCode = match.Groups[5].Value.Trim();
                var message = match.Groups[6].Value.Trim();

                var errorResult = new CompilerErrorResult(filePath, line, column, errorCode, message, severity);

                if (severity.Equals("error", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(errorResult);
                }
                else
                {
                    warnings.Add(errorResult);
                }
            }

            bool success = exitCode == 0 && errors.Count == 0;

            return new ToolResponse
            {
                Result = new BuildResultDto(
                    Success: success,
                    Errors: errors.ToArray(),
                    Warnings: warnings.ToArray(),
                    DurationMs: (int)stopwatch.ElapsedMilliseconds
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Build failed: {ex.Message}" };
        }
        finally
        {
            process?.Dispose();
        }
    }
}
