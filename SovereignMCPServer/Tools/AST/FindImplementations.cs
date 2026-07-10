using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SovereignMCPServer.Tools.AST;

public class FindImplementations : IMcpTool
{
    readonly string _workspaceRoot;

    public FindImplementations(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "find_implementations";

    public string Description =>
        @"Searches all C# files in the workspace to find concrete types that implement a given interface or inherit from an abstract class. Performs file-level symbol mapping across projects using Roslyn AST parsing.";

    public string Category => "inspect";

    public Type ArgType => typeof(FindImplementationsArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var toolArgs = args as FindImplementationsArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(toolArgs.InterfaceName))
            return new ToolResponse { Error = "interface_name is required" };

        try
        {
            string searchRoot = ResolvePath(toolArgs.SearchRoot);

            if (!McpToolManager.IsWithinWorkspace(searchRoot, _workspaceRoot))
                return new ToolResponse { Error = $"Search root is outside workspace: {_workspaceRoot}" };

            string interfaceName = GetSimpleName(toolArgs.InterfaceName);
            var csFiles = Directory.GetFiles(searchRoot, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains("/obj/") && !f.Contains("/bin/") && !f.Contains("/.git/"))
                .ToList();

            var results = new List<ImplementationEntry>();

            foreach (var file in csFiles)
            {
                try
                {
                    string source = await File.ReadAllTextAsync(file);
                    var tree = CSharpSyntaxTree.ParseText(source, cancellationToken: CancellationToken.None);
                    var root = await tree.GetRootAsync(CancellationToken.None);

                    foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                    {
                        if (type is InterfaceDeclarationSyntax && type.Identifier.Text == interfaceName)
                            continue;

                        bool implements = false;

                        if (type.BaseList != null)
                        {
                            foreach (var baseType in type.BaseList.Types)
                            {
                                string baseName = baseType.Type.ToString();
                                if (baseName == interfaceName || baseName.EndsWith($".{interfaceName}"))
                                {
                                    implements = true;
                                    break;
                                }
                            }
                        }

                        if (implements)
                        {
                            string relPath = Path.GetRelativePath(_workspaceRoot, file);
                            results.Add(new ImplementationEntry
                            {
                                TypeName = type.Identifier.Text,
                                FullName = GetQualifiedType(type),
                                File = relPath,
                                Kind = type.Kind().ToString(),
                                Accessibility = GetAccessibility(type),
                                BaseTypes = type.BaseList!.Types.Select(t => t.Type.ToString()).ToList()
                            });
                        }
                    }
                }
                catch
                {
                    // Skip files that fail to parse
                }
            }

            return new ToolResponse
            {
                Result = new FindImplementationsResult(
                    TargetSymbol: interfaceName,
                    Implementations: results,
                    FilesScanned: csFiles.Count
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Search error: {ex.Message}" };
        }
    }

    string ResolvePath(string? searchRoot)
    {
        if (string.IsNullOrEmpty(searchRoot)) return _workspaceRoot;
        return Path.IsPathRooted(searchRoot)
            ? searchRoot
            : Path.Combine(_workspaceRoot, searchRoot);
    }

    static string GetSimpleName(string name)
    {
        int lastDot = name.LastIndexOf('.');
        return lastDot >= 0 ? name.Substring(lastDot + 1) : name;
    }

    static string GetQualifiedType(TypeDeclarationSyntax type)
    {
        var containing = type.Parent as TypeDeclarationSyntax;
        if (containing != null)
            return $"{GetQualifiedType(containing)}.{type.Identifier.Text}";
        return type.Identifier.Text;
    }

    static string GetAccessibility(TypeDeclarationSyntax type)
    {
        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "internal";
    }
}

public record FindImplementationsArgs(
    [property: JsonPropertyName("interface_name")] [property: Required] string InterfaceName,
    [property: JsonPropertyName("search_root")] string? SearchRoot = null
);

public record FindImplementationsResult(
    [property: JsonPropertyName("target_symbol")] string TargetSymbol,
    [property: JsonPropertyName("implementations")] List<ImplementationEntry> Implementations,
    [property: JsonPropertyName("files_scanned")] int FilesScanned
);

public class ImplementationEntry
{
    [JsonPropertyName("type_name")]
    public string TypeName { get; set; } = string.Empty;

    [JsonPropertyName("full_name")]
    public string FullName { get; set; } = string.Empty;

    [JsonPropertyName("file")]
    public string File { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("accessibility")]
    public string Accessibility { get; set; } = string.Empty;

    [JsonPropertyName("base_types")]
    public List<string> BaseTypes { get; set; } = new();
}
