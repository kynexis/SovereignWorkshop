using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SovereignMCPServer.Tools.AST;

public class GetClassStructure : IMcpTool
{
    readonly string _workspaceRoot;

    public GetClassStructure(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "get_class_structure";

    public string Description =>
        @"Returns the class definitions, interface declarations, field definitions, and method signatures within a C# file, omitting long method bodies. Use this to quickly understand a file's structural skeleton.";

    public string Category => "inspect";

    public Type ArgType => typeof(GetClassStructureArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var toolArgs = args as GetClassStructureArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(toolArgs.RelativePath))
            return new ToolResponse { Error = "relative_path is required" };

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

            var namespaces = new List<NamespaceEntry>();
            ProcessNamespace(root, namespaces);

            return new ToolResponse
            {
                Result = new ClassStructureResult(
                    File: fullPath,
                    RelativePath: toolArgs.RelativePath,
                    Namespaces: namespaces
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

    void ProcessNamespace(SyntaxNode root, List<NamespaceEntry> namespaces)
    {
        foreach (var ns in root.DescendantNodes().OfType<NamespaceDeclarationSyntax>())
        {
            var entry = new NamespaceEntry
            {
                Name = ns.Name.ToString(),
                Types = new List<TypeEntry>()
            };

            foreach (var type in ns.ChildNodes().OfType<TypeDeclarationSyntax>())
            {
                entry.Types.Add(ProcessType(type));
            }

            namespaces.Add(entry);
        }

        if (namespaces.Count == 0)
        {
            var entry = new NamespaceEntry
            {
                Name = "(global)",
                Types = new List<TypeEntry>()
            };

            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                entry.Types.Add(ProcessType(type));
            }

            if (entry.Types.Count > 0)
                namespaces.Add(entry);
        }
    }

    TypeEntry ProcessType(TypeDeclarationSyntax type)
    {
        var entry = new TypeEntry
        {
            Kind = type.Kind().ToString(),
            Name = type.Identifier.Text,
            Accessibility = GetAccessibilityType(type),
            BaseList = type.BaseList?.ToString() ?? string.Empty,
            Members = new List<MemberEntry>()
        };

        foreach (var member in type.Members)
        {
            switch (member)
            {
                case FieldDeclarationSyntax field:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "Field",
                        Name = field.Declaration.ToString(),
                        Accessibility = GetAccessibilityField(field),
                        IsStatic = field.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)),
                        IsInitOnly = field.Modifiers.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword))
                    });
                    break;

                case PropertyDeclarationSyntax prop:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "Property",
                        Name = $"{prop.Type} {prop.Identifier}{prop.AccessorList?.ToString() ?? string.Empty}",
                        Accessibility = GetAccessibilityProp(prop),
                        IsStatic = prop.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
                    });
                    break;

                case MethodDeclarationSyntax method:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "Method",
                        Name = $"{method.ReturnType} {method.Identifier}{method.ParameterList}",
                        Accessibility = GetAccessibilityMethod(method),
                        IsStatic = method.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)),
                        IsAbstract = method.Modifiers.Any(m => m.IsKind(SyntaxKind.AbstractKeyword)),
                        IsVirtual = method.Modifiers.Any(m => m.IsKind(SyntaxKind.VirtualKeyword)),
                        IsOverride = method.Modifiers.Any(m => m.IsKind(SyntaxKind.OverrideKeyword))
                    });
                    break;

                case EventDeclarationSyntax evt:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "Event",
                        Name = $"{evt.Type} {evt.Identifier}",
                        Accessibility = GetAccessibilityEvent(evt),
                        IsStatic = evt.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
                    });
                    break;

                case ConstructorDeclarationSyntax ctor:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "Constructor",
                        Name = $"{ctor.Identifier}{ctor.ParameterList}",
                        Accessibility = GetAccessibilityCtor(ctor)
                    });
                    break;

                case ConversionOperatorDeclarationSyntax conv:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "ConversionOperator",
                        Name = $"{conv.ImplicitOrExplicitKeyword} {conv.Type} {conv.ParameterList}",
                        Accessibility = GetAccessibilityBase(conv)
                    });
                    break;

                case OperatorDeclarationSyntax op:
                    entry.Members.Add(new MemberEntry
                    {
                        Kind = "Operator",
                        Name = $"{op.ReturnType} {op.OperatorKeyword}{op.ParameterList}",
                        Accessibility = GetAccessibilityBase(op)
                    });
                    break;
            }
        }

        return entry;
    }

    static string GetAccessibilityType(TypeDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }

    static string GetAccessibilityMethod(MethodDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }

    static string GetAccessibilityField(FieldDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }

    static string GetAccessibilityProp(PropertyDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }

    static string GetAccessibilityEvent(EventDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }

    static string GetAccessibilityCtor(ConstructorDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }

    static string GetAccessibilityBase(BaseMethodDeclarationSyntax node)
    {
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword))) return "public";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.ProtectedKeyword))) return "protected";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.InternalKeyword))) return "internal";
        if (node.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword))) return "private";
        return "private";
    }
}

public record GetClassStructureArgs(
    [property: JsonPropertyName("relative_path")] [property: Required] string RelativePath
);

public record ClassStructureResult(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("relative_path")] string RelativePath,
    [property: JsonPropertyName("namespaces")] List<NamespaceEntry> Namespaces
);

public class NamespaceEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("types")]
    public List<TypeEntry> Types { get; set; } = new();
}

public class TypeEntry
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("accessibility")]
    public string Accessibility { get; set; } = string.Empty;

    [JsonPropertyName("base_list")]
    public string BaseList { get; set; } = string.Empty;

    [JsonPropertyName("members")]
    public List<MemberEntry> Members { get; set; } = new();
}

public class MemberEntry
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("accessibility")]
    public string Accessibility { get; set; } = string.Empty;

    [JsonPropertyName("is_static")]
    public bool IsStatic { get; set; }

    [JsonPropertyName("is_init_only")]
    public bool IsInitOnly { get; set; }

    [JsonPropertyName("is_abstract")]
    public bool IsAbstract { get; set; }

    [JsonPropertyName("is_virtual")]
    public bool IsVirtual { get; set; }

    [JsonPropertyName("is_override")]
    public bool IsOverride { get; set; }
}
