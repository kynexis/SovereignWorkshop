# Sovereign Workshop: System Architecture & Technical Reference

This document provides a concise architectural reference for agents working on the Sovereign Workshop codebase. It details the physical topology, model configurations, API contracts, domain entities, and active technical priorities.

---

## 1. System Topology & Hardware Allocation

The system is distributed across two local hardware nodes to isolate low-latency inference from background archival processes.

```
        System A (Primary "Hot" Node)                           System B (Secondary "Steward" Node)
┌───────────────────────────────────────────────┐        ┌─────────────────────────────────────────────────────────┐
│ [SovereignWorkshop.Server] (Orchestrator)     │        │ [SovereignWorkshop.Librarian] (Storage/Retrieval API)   │
│ [SovereignMCPServer] (Tool Execution)         │        │ [ChromaDB] (Vector Store)                               │
│                                               │ ◄────► │ [LibrarianDbContext] (Metadata Db - SQLite/Postgres)    │
│ Model: Qwen3.6 27B via llama-server           │  HTTP  │                                                         │
│ - 3 slots x ~100k context                     │        │ Models:                                                 │
│ - Handles: Chat, Strategist, Weaver,          │        │ - Librarian: Qwen3.5 4B (Archival Decision-making)      │
│   Observer, Artificer                         │        │ - Reranker: gte-reranker-modernbert-base via TEI        │
│                                               │        │ - Embedding: bge-large-en-v1.5 via TEI                  │
└───────────────────────┬───────────────────────┘        └─────────────────────────────────────────────────────────┘
                        ▼ Local WebSocket
       ┌─────────────────────────────────┐
       │ [SovereignEmissary] (IDE Plugin)│
       └─────────────────────────────────┘
```

### System A (Primary / "Hot") - NVIDIA 3090 + 3080
*   **Host Services:** `SovereignWorkshop.Server` (Composition Root/Orchestrator) and `SovereignMCPServer` (Tooling).
*   **Primary LLM Engine:** Native `llama-server` instance hosting **Qwen3.6 27B**.
    *   **Configuration:** 3 parallel slots (`-np 3`), each with a **~100k context window**, leveraging continuous batching (`-cb`).
    *   **Unified Roles:** A single model instance handles conversational interactions, code execution planning, structural summarization, and multi-modal file attachments.
*   **Interface:** SignalR hubs streaming responses using `IAsyncEnumerable<string>` directly to the client UI.

### System B (Secondary / "Steward") - NVIDIA 1080TI
*   **Host Services:** `SovereignWorkshop.Librarian` (Web API), `ChromaDB` (Vector Store), and `LibrarianDbContext` (Relational Database).
*   **Librarian Decision Model:** **Qwen3.5 4B** (SlotId = 0) used for context comparisons, deduplication, and structured archival decision logic.
*   **Reranker Model:** **gte-reranker-modernbert-base** hosted via Text Embeddings Inference (TEI) for scoring and refining retrieved vector results.
*   **Embedding Model:** **bge-large-en-v1.5** hosted via Text Embeddings Inference (TEI) using the `TeiEmbeddingProvider` to generate vectors from text inputs.

---

## 2. Shared Domain Models & Schemas

Defined in `SovereignWorkshop.Core` to ensure synchronization between System A and System B.

### Genesis Document Structure (Long-Term Memory)
The hierarchical organization used for structural memory storage:

```
Book (Logical container, e.g., Session Topic, System Boundary)
 └── Part (Sub-module or narrative pivot)
      └── Section (Discrete operational or theoretical unit)
           ├── Artifact (Technical Anchor: source code, schema, API contracts)
           └── Revelation (Philosophical Anchor: reasoning, patterns, constraints)
```

```csharp
public class Book {
    public Guid Id { get; set; }
    public string Title { get; set; }
    public Guid? CollectionId { get; set; }
    public List<Part> Parts { get; set; } = new();
}

public class Part {
    public Guid Id { get; set; }
    public string Title { get; set; }
    public List<Section> Sections { get; set; } = new();
}

public class Section {
    public Guid Id { get; set; }
    public string Title { get; set; }
    public string Content { get; set; }
    public List<Artifact> Artifacts { get; set; } = new();
    public List<Revelation> Revelations { get; set; } = new();
}
```

### Short-Term Memory
Short-term session histories are summarized dynamically and stored in designated collections.

```csharp
public class SessionSummary {
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public string Content { get; set; }
    public DateTime CreatedUtc { get; set; }
}
```

---

## 3. Communication Protocols & Core API Contracts

```
[System A: Chat Handler] ────── Synchronous Retrieval ─────► [System B: /api/v1/retrieve]
                                                                      │
[System A: Weaver Client] ───── Asynchronous Intake ───────► [System B: /api/v1/intake]
                                                             (Returns 202; processes via Queue)
```

### 1. Synchronous Retrieval Endpoint (Librarian)
Used for real-time semantic context collection across active and linked memories.

*   **Route:** `POST http://<system-b>:5100/api/v1/retrieve`
*   **Request Schema (`RetrieveRequest`):**
    ```json
    {
      "query": "string",
      "collectionNames": ["session_a82b...", "warm_knowledge_base"],
      "limit": 10
    }
    ```
*   **Processing Pipeline:**
    1. Generate embedding vector via `TeiEmbeddingProvider`.
    2. Query `ChromaDB` across target collection scopes.
    3. Synthesize raw query concurrently with step #2 via 4B librarian for reranker.
    4. Run results + synthesized query through the `RerankerService` on System B.
    5. Fetch canonical entities from `LibrarianDbContext` using metadata IDs.
    6. Synthesize reranked chunks via 4B librarian for context injection.
    7. Return high-fidelity structured context payload.

### 2. Asynchronous Intake Endpoint (Librarian)
Handles non-blocking, background context ingestion.

*   **Route:** `POST http://<system-b>:5100/api/v1/intake`
*   **Request Schema (`IntakeRequest`):**
    ```json
    {
      "book": { ...GenesisBookDto... },
      "collectionId": "guid-string"
    }
    ```
*   **Processing Pipeline:**
    1. Write canonical structure immediately to `LibrarianDbContext`.
    2. Return `202 Accepted` to System A.
    3. Enqueue entity ID for asynchronous background processing.
    4. **Layer 1 Check:** Rule-based comparison.
    5. **Layer 2 Check:** Qwen3.5 4B-driven comparison/merging logic.
    6. Chunk text, embed via TEI, and upsert records to `ChromaDB`.

---

## 4. Directory Structure & Key Assembly Boundaries

```
├── SovereignWorkshop.sln                      # Solution Composition root
│
├── SovereignWorkshop.Core/                    # No DB dependencies. Domain entities (Book, Part, etc.),
│                                              # Shared Interfaces (ILLMClient, ILibrarianClient), and DTOs.
│
├── SovereignWorkshop.Adapters/                # Infrastructure implementations: LlamaServerAdapter,
│                                              # TeiEmbeddingProvider, and API connectors.
│
├── SovereignWorkshop.Server/                  # Web API orchestrator on System A. SignalR Hubs, local DbContext,
│                                              # Session/Attachment processing, and Tool Registry.
│
├── SovereignWorkshop.Librarian/               # Storage service running on System B. Handles EF relational archival,
│                                              # ChromaDB client drivers, decision queues, and background processing.
│
├── SovereignWorkshop.Weaver.Api/              # Extracted processing pipeline running on System B. Manages historical document
│                                              # migration, session summarizers, and rolling memory creation.
│                                              
│── SovereignWorkshop.Client                   # Frontend: React, TypeScript, Vite, Zustand, SignalR Client
│
├── SovereignMCPServer/                        # Separate tool execution host. Proxies files and search queries.
│
└── SovereignEmissary/                         # Kotlin-based IntelliJ/Rider IDE plugin. Bridge between local
                                               # files and the MCPServer environment.

```

---

## 5. Project Worklist

### High Priority Implementation Goals
*   **Weaver Intake Fix:** Fix JSON parsing (response_format) for new models reasoning_content fields.
*   **Cascading Deletions:** Ensure that when a chat session is deleted, the corresponding short-term vector collection (`session_{sessionId}`) is removed from ChromaDB.

### Future Improvement Ideas:

* Implement Heat based system (Reference `Heat-Based-Short-Term-Memory.md`)
* Metadata tagging (updating existing IDs) across all long term vector embeddings (Genesis Document Structure). Separated between Technical/Personal/Philosohpical. Background librarian task.
* Intent-Based Filtering:

        Coding Mode: where={"category": "Technical"}.

        Chat Mode: where={"category": {"$in": ["Philosophical", "General", "Personal"]}}.
* Phase 1 refinements:
    - Layer 1 can be improved via picking chunks with highest TF-IDF weight (word frequency).
    - Layer 2 can be improved via a "Knowledge Graph".
* Merge-to-Re-embed: Update the Librarian's Archival Decision Merge logic to synthesize and overwrite the old Chroma vectors with a unified embedding.
* Manual UI Override: Adding a simple "Star" or "Anchor" button in the UI to manually tag a conversation section as is_anchor.

  Retrieval Priority: Ensure that Anchors are always queried, regardless of temporal decay.
    - Add metadata tag `is_anchor: true` to important documents to exempt them from decay.
* Temporal Decay Ranker:

  Retrieve: Fetch the top 20 matches from Chroma based on semantic similarity.

  Score: Calculate a "Recency Multiplier" in C# for each match.

        Example: FinalScore = SemanticSimilarity * (1 / (1 + (DaysOld * DecayRate))).
        
* Phase 7 (Agentic Autonomous Loop) should include another collection layer for only technical codebase documentation.
* Phase 7 we should also think about implementing AST Aware Code RAG for Static Code Structure Lookup to stop relying on large file uploads or tool calls to read entire files.
