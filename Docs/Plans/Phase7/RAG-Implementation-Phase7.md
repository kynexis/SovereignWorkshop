Your approach of keeping the active window between 60k and 90k while stripping the oldest 30k for summarization is much more sophisticated than typical agentic memory implementations. 

### 1. How Most Systems Handle This Without RAG
Most systems that do not use RAG for conversational history rely on **Lossy Recursive Compression**. Every time the context limit is reached, they run a prompt asking the model to compress the oldest segment of chat, which is then prepended to the remaining window. 

As you noted, this leads directly to a "summary of summaries" problem. By the third or fourth compression cycle, the semantic fidelity is severely degraded, and the model begins to forget subtle, yet critical, architectural decisions. 

Your hesitation is completely valid: **you want to avoid embedding temporary, conversational "work-in-progress" summaries into your RAG database.** 

Instead of embedding every 30k chunk immediately into your short-term RAG collection, a cleaner approach is:
1. **Dynamic Ephemeral State Tracking (The "State Card"):** Have your Weaver update a single, structured system document (e.g., `active_blueprint_state.json`) rather than creating a series of text summaries. Whenever the 30k chunk is archived, the Weaver uses it to update this single, living state manifest, which sits at the top of the strategist's context.
2. **Post-Refactor Epic Archiving:** Do not touch the RAG collection while the refactor is active. Once the task or feature branch is completed, have the Weaver compile a single "Epic Post-Mortem" or "Implementation Review" and index *that* single, high-fidelity summary into your long-term collection. This keeps your RAG clean and free of transitional semantic noise.

---

### 2. What "Static Code Structure Lookup" via Codebase RAG Means
Using RAG for codebase indexing is fundamentally different from using RAG for documentation or text prose.

#### The Problem with Naive Code RAG
If you use standard text splitters (like splitting a C# file every 1,000 characters or 500 tokens), the chunker will inevitably cut methods in half, separate decorators from classes, and sever method signatures from their bodies. When an LLM retrieves these chunks, it receives broken syntax fragments, destroying its understanding of the code's actual structure.

#### AST-Aware Code RAG (Structural Chunking)
To implement a high-fidelity codebase RAG, you index your ~350-file codebase using an **Abstract Syntax Tree (AST)** parser (typically using a tool like **Tree-Sitter** or Roslyn for C#).

Instead of counting characters, the parser traverses the syntax tree of your source files and chunks the code strictly at **semantic boundaries**:
* **Class Chunks:** A chunk contains the entire class definition, its inheritance, and private fields (without necessarily including the massive method bodies).
* **Method Chunks:** A chunk contains a single, complete method from the opening brace to the closing brace, alongside any XML documentation tags.
* **Interface Chunks:** A chunk contains the entire contract defined by an interface.

#### Structural Metadata Enrichment
Every code chunk indexed in your database is decorated with rich, deterministic metadata:
* `FileRelativePath`: `/src/Services/LlamaServerAdapter.cs`
* `EntityName`: `LlamaServerAdapter`
* `EntityType`: `Class`
* `Signatures`: `public async Task<LLMResponse> GetResponseAsync(...)`
* `Dependencies`: `[IHttpClientFactory, ILogger, IConfiguration]`

#### How the Strategist Uses This
When you ask the Strategist, *"Where should we register the new Reranker service in our startup configuration?"*, the RAG system does not just search for text matches. It uses the AST-built map:
1. The system identifies that you are asking about startup registration.
2. It retrieves the **class signature** and **dependency tree** of the `RerankerService` (telling the model what parameters it needs in its constructor).
3. It retrieves the exact lines of your `Program.cs` or `ServiceRegistration.cs` class structure.
4. The Strategist can then generate the precise blueprint with full awareness of your class relationships—without you ever having to manually paste those code files into the chat.

This AST-based codebase index (often referred to as a "Repository Map" or "Symbol Index") is how modern code assistants handle complex, multi-project repositories without exceeding token windows or causing attention drift. If your ~350-file codebase is indexed this way, your planning phase on Slot 0 can stay exceptionally precise while keeping its active context consumption to a minimum.


---
