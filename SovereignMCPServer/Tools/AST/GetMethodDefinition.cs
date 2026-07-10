using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SovereignMCPServer.Tools.AST;

public class GetMethodDefinition : IMcpTool
{
    readonly string _workspaceRoot;

    public GetMethodDefinition(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "get_method_definition";

    public string Description =>
        @"Extracts the full definition of a specific method from a C# file, including XML documentation comments. Returns the exact source text from opening to closing brace.";

    public string Category => "inspect";

    public Type ArgType => typeof(GetMethodDefinitionArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var toolArgs = args as GetMethodDefinitionArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(toolArgs.RelativePath))
            return new ToolResponse { Error = "relative_path is required" };

        if (string.IsNullOrEmpty(toolArgs.MethodName))
            return new ToolResponse { Error = "method_name is required" };

        try
        {
            string fullPath = ResolvePath(toolArgs.RelativePath);

            if (!McpToolManager.IsWithinWorkspace(fullPath, _workspaceRoot))
                return new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" };

            if (!File.Exists(fullPath))
                return new ToolResponse { Error = $"File not found: {fullPath}" };

            string source = await File.ReadAllTextAsync(fullPath);
            var tree = CSharpSyntaxTree.ParseText(source);
            var root = await tree.GetRootAsync();

            var methods = root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(m => m.Identifier.Text == toolArgs.MethodName)
                .ToList();

            if (methods.Count == 0)
                return new ToolResponse { Error = $"Method '{toolArgs.MethodName}' not found in {fullPath}" };

            var results = new List<MethodDefinitionEntry>();

            foreach (var method in methods)
            {
                var xmlDoc = method.GetLeadingTrivia()
                    .Where(t => t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                            || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                    .Select(t => t.ToString())
                    .FirstOrDefault();

                var bodyText = method.Body != null
                    ? method.Body.ToString()
                    : method.ExpressionBody?.Expression.ToString() ?? string.Empty;

                var signature = $"{method.ReturnType} {method.Identifier}{method.ParameterList}";

                results.Add(new MethodDefinitionEntry
                {
                    MethodName = toolArgs.MethodName,
                    Signature = signature,
                    Body = bodyText,
                    XmlDoc = xmlDoc ?? string.Empty,
                    LineStart = method.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    LineEnd = method.GetLocation().GetLineSpan().EndLinePosition.Line + 1
                });
            }

            return new ToolResponse
            {
                Result = new MethodDefinitionResult(
                    File: fullPath,
                    RelativePath: toolArgs.RelativePath,
                    Methods: results
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"AST parse error: {ex.Message}" };
        }
    }

    string ResolvePath(string relativePath)
    {
        return Path.IsPathRooted(relativePath)
            ? relativePath
            : Path.Combine(_workspaceRoot, relativePath);
    }
}

public record GetMethodDefinitionArgs(
    [property: JsonPropertyName("relative_path")] [property: Required] string RelativePath,
    [property: JsonPropertyName("method_name")] [property: Required] string MethodName
);

public record MethodDefinitionResult(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("relative_path")] string RelativePath,
    [property: JsonPropertyName("methods")] List<MethodDefinitionEntry> Methods
);

public class MethodDefinitionEntry
{
    [JsonPropertyName("method_name")]
    public string MethodName { get; set; } = string.Empty;

    [JsonPropertyName("signature")]
    public string Signature { get; set; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;

    [JsonPropertyName("xml_doc")]
    public string XmlDoc { get; set; } = string.Empty;

    [JsonPropertyName("line_start")]
    public int LineStart { get; set; }

    [JsonPropertyName("line_end")]
    public int LineEnd { get; set; }
}
