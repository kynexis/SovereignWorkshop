using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.FileSystem;

public class ReadFile : IMcpTool
{
    readonly string _workspaceRoot;

    public ReadFile(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "read_file";

    public string Description =>
        @"Read a text file. Use offset (1-based line number) and limit to page through large files.";

    public string Category => "inspect";

    public Type ArgType => typeof(ReadFileArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var readArgs = args as ReadFileArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(readArgs.Path))
            return new ToolResponse { Error = "Path is required" };

        try
        {
            string fullPath = Path.IsPathRooted(readArgs.Path)
                ? Path.GetFullPath(readArgs.Path)
                : Path.GetFullPath(Path.Combine(_workspaceRoot, readArgs.Path));

            if (!McpToolManager.IsWithinWorkspace(fullPath, _workspaceRoot))
                return new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" };

            if (!File.Exists(fullPath))
                return new ToolResponse { Error = $"File not found: {fullPath}" };

            string[] lines = await File.ReadAllLinesAsync(fullPath);
            int totalLines = lines.Length;

            if (totalLines == 0)
                return new ToolResponse { Result = new FileContentResult(Content: "", TotalLines: 0) };

            int start = Math.Max(0, readArgs.Offset - 1);

            if (start >= totalLines)
                return new ToolResponse
                {
                    Result = new FileContentResult(
                        Content: "File is shorter than requested line range.",
                        TotalLines: totalLines
                    )
                };

            const long MaxLimit = 10000;
            long effectiveLimit = readArgs.Limit.HasValue
                ? Math.Min(MaxLimit, readArgs.Limit.Value)
                : MaxLimit;
            int end = Math.Min(totalLines, start + (int)effectiveLimit);

            string[] chunk = lines.Skip(start).Take(end - start).ToArray();

            return new ToolResponse
            {
                Result = new FileContentResult(
                    Content: string.Join("\n", chunk),
                    TotalLines: totalLines
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Error reading file: {ex.Message}" };
        }
    }
}
