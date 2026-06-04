This design does not conflict with your existing RAG system on System B. Rather, it introduces a clean **separation of concerns** that solves a major challenge of local agent architectures: keeping codebase representations accurate without burning VRAM or running into synchronization issues.

The addition of external Model Context Protocol (MCP) servers clarifies the boundary between **Semantic/Conceptual RAG** (System B) and **Deterministic/Structural AST Search** (System A).

---

### 1. The Division of Labor

Instead of forcing your **Librarian (System B)** to handle both high-level system memory and raw, rapidly changing source code, the responsibilities are divided:

| Dimension | System B: Conceptual Vector RAG (Librarian) | System A: Local AST MCP Server (e.g., `ast-grep` / Tree-Sitter) |
| :--- | :--- | :--- |
| **Primary Focus** | Conceptual, architectural, philosophical, and historical memory (Genesis documents, session histories, architectural constraints). | Concrete codebase structure, file parsing, code matching, and type/symbol locations on active disks. |
| **Technology** | `ChromaDB` (bge-large-en embeddings) + `Reranker` (ModernBERT) + Qwen3.5-4B. | Local executable parser executing via `SovereignMCPServer`. |
| **Data Nature** | Fuzzy, semantic, natural language. | Hard, deterministic, syntax-tree aware. |
| **Query Example** | *"What decisions did we make regarding structural memory decay during last week's sessions?"* | *"Find all classes in this folder implementing the `IArchiveService` interface."* |

---

### 2. How AST and MCP Relate in Practice

An **Abstract Syntax Tree (AST)** parser (such as `tree-sitter` or the C# Roslyn compiler) processes code as a hierarchical tree of syntactic components (classes, methods, parameters, brackets) rather than a flat block of text. 

An **MCP Server** wraps this local parser and exposes its capabilities to the LLM as discrete tools.

For example, when using an AST-based MCP server (like `ast-grep-mcp` or a custom tool executing locally on System A), the **Observer (Slot 1)** can call tools such as:

```json
// Tool Call from Slot 1
{
  "name": "find_code",
  "arguments": {
    "pattern": "class $CLASS implements IArchiveService { $$$ }"
  }
}
```

The local MCP server executes the parser on System A's disk, identifies the exact file location, and returns only the matching code block. 

---

### 3. Why This Is More Reliable Than Traditional "Codebase RAG"

Attempting to chunk, embed, and store all ~350 source code files in a vector database like ChromaDB often introduces three distinct failure modes:

1. **The Out-of-Sync Vector Problem:** If the Artificer edits `LlamaServerAdapter.cs` on System A, the vector database on System B immediately becomes outdated. Keeping vector stores continuously synchronized with active disk modifications during an autonomous code loop is complex and error-prone.
2. **Lossy Chunking:** Traditional RAG splitters (e.g., splitting every 500 characters) frequently slice methods in half, stripping necessary structural context.
3. **Semantic Vagueness:** Vector search is inherently fuzzy. If an LLM searches for a method named `Register`, semantic embeddings may return irrelevant code that happens to discuss "registration," while missing the actual class registration implementation.

By utilizing **Local AST MCP Tools** on System A, the Observer reads the *live code on disk* deterministically in milliseconds. It retrieves exact syntax blocks, file pathways, and method signatures without ever needing to query a vector database.

---

### 4. Integrating This into Your Workflow

To implement this division cleanly:

1. **Keep System B Focused on History and Design:** Use System B's database and ChromaDB for your "Genesis" memory (architecture patterns, session summaries, decisions, external documentation).
2. **Let System A Interrogate the Live Code:** Add a localized, syntax-aware tool execution layer to `SovereignMCPServer` on System A (such as wrapping the `ast-grep` CLI or similar tree-sitter tools).
3. **Minimize Vector Updates During Loops:** When the Artificer makes edits, you do not need to re-embed the code. The Observer uses the local AST MCP tools to instantly view the updated file structure on disk. 
4. **Post-Epic Archiving:** Only when a development cycle is complete (e.g., a feature branch is merged) does the Weaver compile an "Implementation Review" (using Genesis's Book/Part/Section structure) and send it as an intake request to System B's Librarian to update long-term semantic memory.


---

The "out-of-sync vector" bottleneck is indeed one of the most common pitfalls in production agentic engineering. When a system tries to treat code files as standard text chunks in a vector database, the filesystem-to-embedding synchronization loop often becomes fragile during rapid, multi-file refactors.

By drawing this sharp boundary, the architecture for both systems becomes significantly more manageable:

### 1. Simplified Database Design on System B
Because System B is no longer acting as a real-time, dynamic "code mirror," you do not need complex file-watcher daemons updating ChromaDB collections on every file save. 
* System B's database remains a **read-heavy conceptual archive**. 
* Collections only need to be updated when a major milestone is hit, a session is summarized, or external documentation is manually imported. This keeps System B's SQLite/Postgres and ChromaDB instances highly stable and lightweight.

### 2. Absolute Ground Truth on System A
When **Slot 1 (the Observer)** or **Slot 2 (the Artificer)** queries the codebase using local AST MCP tools, they are querying the exact bytes currently saved on the SSD of System A.
* If the Artificer writes a new method, the Observer can immediately "see" it and parse its syntax tree on the next turn.
* There is zero latency waiting for an embedding model or vector database to catch up.
* The code context returned to the LLM is deterministic, containing complete methods, classes, or interfaces rather than cut-off text segments.

### 3. Clear Routing Logic for the Orchestrator
When building your orchestrator in `SovereignWorkshop.Server`, the routing logic for context gathering becomes straightforward:

```csharp
// Example conceptual orchestrator routing
public async Task<string> GatherContextAsync(string query, ContextType type)
{
    if (type == ContextType.ConceptualOrHistorical)
    {
        // Query System B's Librarian via HTTP for design decisions,
        // session history, or architectural constraints.
        return await _librarianClient.RetrieveAsync(query);
    }
    else // ContextType.StructuralCode
    {
        // Execute local MCP tools on System A to query live files
        // using AST-grep or direct file readers.
        return await _mcpToolExecutor.ExecuteSearchAsync(query);
    }
}
```

This clean separation keeps your VRAM footprint predictable and ensures that your agents are always making decisions based on the absolute ground truth of your active directory.
