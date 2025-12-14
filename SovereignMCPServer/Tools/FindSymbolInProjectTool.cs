using Microsoft.CodeAnalysis;
﻿using Microsoft.CodeAnalysis.CSharp;
﻿using Microsoft.CodeAnalysis.CSharp.Syntax; // Necessary for the Walker
﻿using Newtonsoft.Json;
﻿using SovereignMCPServer.Models;
﻿using SovereignMCPServer.Clients; // Added
﻿
﻿namespace SovereignMCPServer.Tools;
﻿
﻿public class FindSymbolInProjectTool : IMcpTool
﻿{
﻿    public string Name => "find_symbol_in_project";
﻿    public string Description => "Searches the project (proxied via SovereignEmissary) for C# symbol definitions (classes, methods, etc.) and returns their locations.";
﻿    public Type ArgType => typeof(FindSymbolArgs);
﻿
﻿    private readonly ISovereignEmissaryClient _emissaryClient; // Added
﻿
﻿    public FindSymbolInProjectTool(ISovereignEmissaryClient emissaryClient) // Added constructor
﻿    {
﻿        _emissaryClient = emissaryClient;
﻿    }
﻿
﻿    public async Task<object> ExecuteAsync(object args)
﻿    {
﻿        var toolArgs = (FindSymbolArgs)args;
﻿        
﻿        var results = new List<SymbolLocation>();
﻿
﻿        // Step 1: Use Emissary to search for relevant files (e.g., all .cs files)
﻿        var allCsFiles = await _emissaryClient.SearchFilesAsync("*.cs"); // Assuming pattern can be glob-like
﻿
﻿        foreach (var filePath in allCsFiles)
﻿        {
﻿            try
﻿            {
﻿                // Step 2: Use Emissary to read the content of each file
﻿                var fileContent = await _emissaryClient.ReadFileAsync(filePath);
﻿                
﻿                var syntaxTree = CSharpSyntaxTree.ParseText(fileContent, path: filePath);
﻿                var root = await syntaxTree.GetRootAsync();
﻿                
﻿                var walker = new SymbolFinder(toolArgs.SymbolName, syntaxTree, results);
﻿                walker.Visit(root);
﻿            }
﻿            catch (Exception ex)
﻿            {
﻿                // Log and continue if a file cannot be read or parsed
﻿                Console.Error.WriteLine($"Error processing file '{filePath}' via Emissary: {ex.Message}");
﻿            }
﻿        }
﻿
﻿        return new ToolResponse(Result: results);
﻿    }
﻿    
﻿    // --- THE WARP CORE NAVIGATOR ---
﻿    // This private, nested class is our specialized Roslyn agent.
﻿    private class SymbolFinder : CSharpSyntaxWalker
﻿    {
﻿        private readonly string _symbolName;
﻿        private readonly SyntaxTree _syntaxTree;
﻿        private readonly List<SymbolLocation> _results;
﻿
﻿        public SymbolFinder(string symbolName, SyntaxTree syntaxTree, List<SymbolLocation> results)
﻿        {
﻿            _symbolName = symbolName;
﻿            _syntaxTree = syntaxTree;
﻿            _results = results;
﻿        }
﻿
﻿        // We override the methods for the types of symbols we care about.
﻿        
﻿        public override void VisitClassDeclaration(ClassDeclarationSyntax node)
﻿        {
﻿            if (node.Identifier.ValueText == _symbolName)
﻿            {
﻿                AddResult(node);
﻿            }
﻿            base.VisitClassDeclaration(node); // Continue walking down the tree
﻿        }
﻿
﻿        public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
﻿        {
﻿            if (node.Identifier.ValueText == _symbolName)
﻿            {
﻿                AddResult(node);
﻿            }
﻿            base.VisitRecordDeclaration(node);
﻿        }
﻿        
﻿        public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node)
﻿        {
﻿            if (node.Identifier.ValueText == _symbolName)
﻿            {
﻿                AddResult(node);
﻿            }
﻿            base.VisitInterfaceDeclaration(node);
﻿        }
﻿
﻿        public override void VisitMethodDeclaration(MethodDeclarationSyntax node)
﻿        {
﻿            if (node.Identifier.ValueText == _symbolName)
﻿            {
﻿                AddResult(node);
﻿            }
﻿            base.VisitMethodDeclaration(node);
﻿        }
﻿
﻿        private void AddResult(SyntaxNode node)
﻿        {
﻿            var position = node.GetLocation().GetLineSpan();
﻿            var location = new SymbolLocation(
﻿                FilePath: _syntaxTree.FilePath.Replace(Directory.GetCurrentDirectory() + Path.DirectorySeparatorChar, ""), // Make path relative
﻿                LineNumber: position.StartLinePosition.Line + 1, // Line numbers are 0-indexed
﻿                Snippet: node.ToFullString().Trim()
﻿            );
﻿            _results.Add(location);
﻿        }
﻿    }
﻿}
﻿