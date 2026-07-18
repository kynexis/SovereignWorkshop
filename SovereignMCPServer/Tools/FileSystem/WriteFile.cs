using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.FileSystem;

public class WriteFile : IMcpTool
{
    readonly string _workspaceRoot;

    public WriteFile(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "write_file";

    public string Description =>
        "Write content to a file. Creates parent directories if they don't exist.";

    public string Category => "edit";

    public Type ArgType => typeof(WriteFileArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var writeArgs = args as WriteFileArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(writeArgs.Path))
            return new ToolResponse { Error = "Path is required" };

        if (string.IsNullOrEmpty(writeArgs.Content))
            return new ToolResponse { Error = "Content is required" };

        try
        {
            string fullPath = Path.IsPathRooted(writeArgs.Path)
                ? Path.GetFullPath(writeArgs.Path)
                : Path.GetFullPath(Path.Combine(_workspaceRoot, writeArgs.Path));

            if (!McpToolManager.IsWithinWorkspace(fullPath, _workspaceRoot))
                return new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" };

            bool existed = File.Exists(fullPath);

            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            await File.WriteAllTextAsync(fullPath, writeArgs.Content);

            return new ToolResponse
            {
                Result = new WriteFileResult(
                    Path: fullPath,
                    Existed: existed
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Error writing file: {ex.Message}" };
        }
    }
}
