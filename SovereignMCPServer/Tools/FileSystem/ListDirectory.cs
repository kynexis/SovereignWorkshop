using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.FileSystem;

public class ListDirectory : IMcpTool
{
    readonly string _workspaceRoot;

    public ListDirectory(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "list_directory";

    public string Description =>
        @"List directory contents. Use offset (0-based) and limit to page through large directories.";

    public string Category => "search";

    public Type ArgType => typeof(ListDirectoryArgs);

    public Task<object> ExecuteAsync(object args)
    {
        var listArgs = args as ListDirectoryArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(listArgs.Path))
            return Task.FromResult<object>(new ToolResponse { Error = "Path is required" });

        try
        {
            string fullPath = Path.IsPathRooted(listArgs.Path)
                ? Path.GetFullPath(listArgs.Path)
                : Path.GetFullPath(Path.Combine(_workspaceRoot, listArgs.Path));

            if (!McpToolManager.IsWithinWorkspace(fullPath, _workspaceRoot))
                return Task.FromResult<object>(new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" });

            if (!Directory.Exists(fullPath))
                return Task.FromResult<object>(new ToolResponse { Error = $"Directory not found: {fullPath}" });

            var allEntries = new List<DirectoryEntry>();

            foreach (var dir in Directory.EnumerateDirectories(fullPath))
            {
                allEntries.Add(new DirectoryEntry(
                    Name: Path.GetFileName(dir)!,
                    IsDirectory: true
                ));
            }

            foreach (var file in Directory.EnumerateFiles(fullPath))
            {
                allEntries.Add(new DirectoryEntry(
                    Name: Path.GetFileName(file)!,
                    IsDirectory: false
                ));
            }

            allEntries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            int total = allEntries.Count;

            var paged = allEntries
                .Skip(listArgs.Offset)
                .Take(listArgs.Limit ?? total)
                .ToArray();

            return Task.FromResult<object>(new ToolResponse
            {
                Result = new DirectoryContentResult(
                    Entries: paged,
                    Total: total
                )
            });
        }
        catch (Exception ex)
        {
            return Task.FromResult<object>(new ToolResponse { Error = $"Error listing directory: {ex.Message}" });
        }
    }
}
