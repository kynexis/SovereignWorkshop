# Sovereign Workshop: System Architecture & Technical Reference

This document provides the system topology, domain entity schemas, communication contracts, and the active technical blueprint for the **Phase 7 Autonomous Loop**.

---

## 1. System Topology & Hardware Allocation

The system is split across two local hardware nodes to isolate real-time, low-latency execution and editing loops from background archival, embedding, and database management processes.

```
        System A (Primary "Hot" Node)                           System B (Secondary "Steward" Node)
┌───────────────────────────────────────────────┐        ┌─────────────────────────────────────────────────────────┐
│ [SovereignWorkshop.Server] (Orchestrator)     │        │ [SovereignWorkshop.Librarian] (Storage/Retrieval API)   │
│ [SovereignMCPServer] (Tool Execution)         │        │ [ChromaDB] (Vector Store)                               │
│                                               │ ◄────► │ [LibrarianDbContext] (Metadata Db - SQLite/Postgres)    │
│ Model: Qwen3.6 27B via llama-server           │  HTTP  │                                                         │
│ - 3 slots x ~100k context                     │        │ Models:                                                 │
│ - 8-bit Quantized KV Cache (q8_0)             │        │ - Librarian: Qwen3.5 4B (Archival Decision-making)      │
│ - Handles: Strategist (Slot 0)                │        │ - Reranker: gte-reranker-modernbert-base via TEI        │
│   Observer (Slot 1), Artificer (Slot 2)       │        │ - Embedding: bge-large-en-v1.5 via TEI                  │
└───────────────────────┬───────────────────────┘        └─────────────────────────────────────────────────────────┘
                        ▼ Local WebSocket
       ┌─────────────────────────────────┐
       │ [SovereignEmissary] (IDE Plugin)│
       └─────────────────────────────────┘
```

### System A (Primary / "Hot") - NVIDIA 3090 + 3080
*   **Host Services:** `SovereignWorkshop.Server` (Composition Root/Orchestrator) and `SovereignMCPServer` (Tooling).
*   **Primary LLM Engine:** Native `llama-server` instance hosting **Qwen3.6 27B** on System A.
    *   **Parallel Slots Configuration:** 3 parallel slots (`-np 3`), each with a **~100k context window**, running continuous batching (`-cb`).
    *   **VRAM Optimization:** Configured with **8-bit quantized KV caching** (`-ctk q8_0 -ctv q8_0` with `--flash-attn`). This fits the model weights (~18 GB at Q4_K_M) alongside all three 100k context caches comfortably inside the physical VRAM boundaries of the 3090 + 3080 without spilling over to system RAM.
*   **User Interface:** SignalR hubs streaming responses using `IAsyncEnumerable<string>` directly to the web client and the `SovereignEmissary` IDE plugin.

### System B (Secondary / "Steward") - NVIDIA 1080TI
*   **Host Services:** `SovereignWorkshop.Librarian` (Web API), `ChromaDB` (Vector Store), and `LibrarianDbContext` (Relational Database).
*   **Librarian Decision Model:** **Qwen3.5 4B** (SlotId = 0) utilized for semantic comparison, deduplication, and structured archival decision logic.
*   **Reranker Model:** **gte-reranker-modernbert-base** hosted via Text Embeddings Inference (TEI) on System B for scoring and refining retrieved vector results.
*   **Embedding Model:** **bge-large-en-v1.5** hosted via TEI using the `TeiEmbeddingProvider`.

---

## 2. Parallel Slot Allocation & Handoff Protocol

To isolate interactive user chatting from long-running autonomous tasks, the three `llama-server` slots are partitioned into distinct operational planes:

```
                  +-----------------------------------+
                  |      User Interaction (UI)        |
                  +-----------------+-----------------+
                                    |
                                    v
+-----------------------------------------------------------------------------+
| SLOT 0: The Strategist / Chat Core                                          |
| - Context: ~100k                                                            |
| - Action: Interactive planning, architecting, and blueprint creation.       |
| - Design: Bypasses the active execution loop; remains open for user chat    |
|           and strategic course-corrections.                                 |
+-----------------------------------+-----------------------------------------+
                                    |
                    Generates &     | (Handoff)
                    Persists JSON   v
+-----------------------------------------------------------------------------+
| SLOT 1: The Observer (Loop PM & Inspector)                                  |
| - Context: ~100k                                                            |
| - Action: Ingests blueprint, decomposes steps, and reviews execution diffs. |
| - Subagent Duty: Spawns transient codebase-search tasks using MCP.          |
+-----------------------------------+-----------------------------------------+
                                    |                 ^
                        Instructs   |                 | Returns Diffs / 
                        Artificer   |                 | Build Outputs
                                    v                 |
+-----------------------------------------------------+------------------------+
| SLOT 2: The Artificer (The Builder / Execution)                             |
| - Context: ~100k                                                            |
| - Action: Executes edits using Emissary/MCP tools based on active tasks.    |
+-----------------------------------------------------------------------------+
```

### Handoff Mechanics (Strategist $\rightarrow$ Loop)
1.  **Planning:** The user interacts with the **Strategist (Slot 0)** to design a refactor or feature.
2.  **Blueprint Generation:** Once an execution path is decided, the Strategist generates a structured JSON `ExecutionBlueprint` containing high-level milestones and targeted file paths.
3.  **Active Loop Handoff:** The orchestrator writes the `ExecutionBlueprint` to the local session. It then initializes the autonomous agent loop, passing the blueprint to the **Observer (Slot 1)** and **Artificer (Slot 2)** to begin execution. Slot 0 is freed, allowing the user to continue chatting, auditing, or revising strategies while the loop runs.

---

## 5. Domain Models & Core Schemas (`SovereignWorkshop.Core`)

```csharp
namespace SovereignWorkshop.Core.Domain;

// Genesis Memory Structure for Long-Term Memory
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

// Session Summary DTOs for Ephemeral History
public class SessionSummary {
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public string Content { get; set; }
    public DateTime CreatedUtc { get; set; }
}

// Structured Blueprint Handed to the Observer
public class ExecutionBlueprint {
    public Guid Id { get; set; }
    public string MasterObjective { get; set; }
    public string TargetProject { get; set; }
    public List<string> FileScopes { get; set; } = new();
    public List<BlueprintMilestone> Milestones { get; set; } = new();
}

public class BlueprintMilestone {
    public int Order { get; set; }
    public string Description { get; set; }
    public List<string> Dependencies { get; set; } = new();
}
```

---

## 6. Core API Contracts (System A $\leftrightarrow$ System B)

### 1. Synchronous Retrieval Endpoint
*   **Route:** `POST http://<system-b>:5100/api/v1/retrieve`
*   **Request Schema (`RetrieveRequest`):**
    ```json
    {
      "query": "string",
      "collectionNames": ["session_a82b...", "warm_knowledge_base"],
      "limit": 10
    }
    ```
*   **Response Payload (`RetrieveResponse`):** Returns high-fidelity context chunks ranked and verified by the ModernBERT reranker, optimized for injection inside `<context>` tags.

### 2. Asynchronous Intake Endpoint
*   **Route:** `POST http://<system-b>:5100/api/v1/intake`
*   **Request Schema (`IntakeRequest`):**
    ```json
    {
      "book": { "Id": "guid", "Title": "System Update", "Parts": [] },
      "collectionId": "guid-string"
    }
    ```
*   **Process:** Immediately records metadata to the SQLite/Postgres DB, returns a `202 Accepted` status, and processes the text chunking, TEI embeddings, and ChromaDB upserts in the background.

---

## 6. Retrieval Pipeline Flow
*   **Flow Diagram:**
    ```
    User Query -> Text Embedding -> Semantic Search -> Retrieval of Top-N Chunks -> User Query Synthesis
     -> Contextual Relevance Ranking -> Reranked Chunks Synthesized -> Context Injection -> Response Generation
    ```
*   **Notes**
    - Synthesis for both steps performed by 4B LLM on Librarian (System B)
    - User Query Synthesis + Retrieval of Top-N Chunks is concurrent

## 8. Future Improvement Ideas

* Implement Heat based system (Reference `Heat-Based-Short-Term-Memory.md`)
* Metadata tagging (updating existing IDs) across all long term vector embeddings (Genesis Memory Structure). Separated between Technical/Personal/Philosohpical. Background librarian task.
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
