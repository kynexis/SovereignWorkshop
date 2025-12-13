using SovereignMCPServer.Models;
using Newtonsoft.Json;

namespace SovereignMCPServer.Tools;

// The arguments record is correct as a top-level type in the namespace.
public record GetFileTextByPathArgs(
    [property: JsonProperty("path_in_project")] string PathInProject
);

public class GetFileTextByPathTool : IMcpTool
{
    public string Name => "get_file_text_by_path";
    public string Description => "Retrieves the text content of a file using its path relative to the project root.";
    public Type ArgType => typeof(GetFileTextByPathArgs);
    public async Task<object> ExecuteAsync(object args)
    {
        var toolArgs = (GetFileTextByPathArgs)args;
        
        // This is a safety check. Path.Combine can be tricky with absolute paths.
        // Let's ensure the path is treated as relative.
        var pathInProject = toolArgs.PathInProject.TrimStart('/', '\\');
        var projectRoot = Directory.GetCurrentDirectory();
        var fullPath = Path.Combine(projectRoot, pathInProject);

        if (!File.Exists(fullPath))
        {
            // The tool now wraps its own errors in the standard response object.
            return new ToolResponse(Error: $"File not found at '{fullPath}'");
        }

        try
        {
            var fileContent = await File.ReadAllTextAsync(fullPath);
            
            // The tool now wraps its own success result in the standard response object.
            return new ToolResponse(Result: fileContent);
        }
        catch (Exception ex)
        {
            // It can even handle its own internal exceptions gracefully.
            return new ToolResponse(Error: $"Failed to read file: {ex.Message}");
        }
    }
}