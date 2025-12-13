using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax; // Necessary for the Walker
using Newtonsoft.Json;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools;

public class FindSymbolInProjectTool : IMcpTool
{
    public string Name => "find_symbol_in_project";
    public string Description => "Searches the C# project for symbol definitions (classes, methods, etc.) and returns their locations.";
    public Type ArgType => typeof(FindSymbolArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var toolArgs = (FindSymbolArgs)args;
        var projectRoot = Directory.GetCurrentDirectory();
        var allCsFiles = Directory.EnumerateFiles(projectRoot, "*.cs", SearchOption.AllDirectories);

        var results = new List<SymbolLocation>();

        foreach (var filePath in allCsFiles)
        {
            var fileContent = await File.ReadAllTextAsync(filePath);
            var syntaxTree = CSharpSyntaxTree.ParseText(fileContent, path: filePath);
            var root = await syntaxTree.GetRootAsync();
            
            // Create and deploy our walker
            var walker = new SymbolFinder(toolArgs.SymbolName, syntaxTree, results);
            walker.Visit(root);
        }

        return new ToolResponse(Result: results);
    }
    
    // --- THE WARP CORE NAVIGATOR ---
    // This private, nested class is our specialized Roslyn agent.
    private class SymbolFinder : CSharpSyntaxWalker
    {
        private readonly string _symbolName;
        private readonly SyntaxTree _syntaxTree;
        private readonly List<SymbolLocation> _results;

        public SymbolFinder(string symbolName, SyntaxTree syntaxTree, List<SymbolLocation> results)
        {
            _symbolName = symbolName;
            _syntaxTree = syntaxTree;
            _results = results;
        }

        // We override the methods for the types of symbols we care about.
        
        public override void VisitClassDeclaration(ClassDeclarationSyntax node)
        {
            if (node.Identifier.ValueText == _symbolName)
            {
                AddResult(node);
            }
            base.VisitClassDeclaration(node); // Continue walking down the tree
        }

        public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
        {
            if (node.Identifier.ValueText == _symbolName)
            {
                AddResult(node);
            }
            base.VisitRecordDeclaration(node);
        }
        
        public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node)
        {
            if (node.Identifier.ValueText == _symbolName)
            {
                AddResult(node);
            }
            base.VisitInterfaceDeclaration(node);
        }

        public override void VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            if (node.Identifier.ValueText == _symbolName)
            {
                AddResult(node);
            }
            base.VisitMethodDeclaration(node);
        }

        private void AddResult(SyntaxNode node)
        {
            var position = node.GetLocation().GetLineSpan();
            var location = new SymbolLocation(
                FilePath: _syntaxTree.FilePath.Replace(Directory.GetCurrentDirectory() + Path.DirectorySeparatorChar, ""), // Make path relative
                LineNumber: position.StartLinePosition.Line + 1, // Line numbers are 0-indexed
                Snippet: node.ToFullString().Trim()
            );
            _results.Add(location);
        }
    }
}