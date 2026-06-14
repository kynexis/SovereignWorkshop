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
│ - 2 slots x ~60k context each                 │        │ Models:                                                 │
│ - 8-bit Quantized KV Cache (q8_0)             │        │ - Librarian: Qwen3.5 4B (Archival Decision-making)      │
│ - Handles: Strategist (Slot 0) [saved/erased] │        │ - Reranker: gte-reranker-modernbert-base via TEI        │
│   Observer (Slot 0), Artificer (Slot 1)       │        │ - Embedding: bge-large-en-v1.5 via TEI                  │
└───────────────────────┬───────────────────────┘        └─────────────────────────────────────────────────────────┘
                        ▼ Local WebSocket
       ┌─────────────────────────────────┐
       │ [SovereignEmissary] (IDE Plugin)│
       └─────────────────────────────────┘
```

### System A (Primary / "Hot") - NVIDIA 3090 + 3080
*   **Host Services:** `SovereignWorkshop.Server` (Composition Root/Orchestrator) and `SovereignMCPServer` (Tooling).
*   **Primary LLM Engine:** Native `llama-server` instance hosting **Qwen3.6 27B** on System A.
*   **Parallel Slots Configuration:** 2 parallel slots (`-np 2`), each with a **~60k context window** (can be raised to ~90k with lower model quant if necessary), running continuous batching (`-cb`).
*   **User Interface:** SignalR hubs streaming responses using `IAsyncEnumerable<string>` directly to the web client and the `SovereignEmissary` IDE plugin.

### System B (Secondary / "Steward") - NVIDIA 1080TI
*   **Host Services:** `SovereignWorkshop.Librarian` (Web API), `ChromaDB` (Vector Store), and `LibrarianDbContext` (Relational Database).
*   **Librarian Decision Model:** **Qwen3.5 4B** (SlotId = 0) utilized for semantic comparison, deduplication, and structured archival decision logic.
*   **Reranker Model:** **gte-reranker-modernbert-base** hosted via Text Embeddings Inference (TEI) on System B for scoring and refining retrieved vector results.
*   **Embedding Model:** **bge-large-en-v1.5** hosted via TEI using the `TeiEmbeddingProvider`.

---

## 2. Parallel Slot Allocation & Handoff Protocol

To isolate interactive user chatting from long-running autonomous tasks, the two `llama-server` slots are partitioned into distinct operational planes. Slot 0 is time-multiplexed: the Strategist's KV cache is saved to disk before the Observer takes over, and restored via `/restore-strategist` when needed.

```
                  +-----------------------------------+
                  |      User Interaction (UI)        |
                  +-----------------+-----------------+
                                  |
                                  v
+-----------------------------------------------------------------------------+
| SLOT 0: The Strategist → The Observer (time-multiplexed)                    |
| - Context: ~60k                                                            |
| - Phase 1 (Strategist): Interactive planning, architecting, blueprint creation.|
| - Handoff (/commit-plan): Save KV cache → erase slot → Observer takes over.  |
| - Phase 2 (Observer): Ingests blueprint, decomposes steps, reviews diffs.   |
| - Subagent Duty: Spawns transient codebase-search tasks using MCP.          |
| - Restore (/restore-strategist): Load Strategist KV cache back into Slot 0.  |
+-----------------------------------+-----------------------------------------+
                                  |                 ^
                      Instructs   |                 | Returns Diffs /
                      Artificer   |                 | Build Outputs
                                  v                 |
+-----------------------------------------------------+------------------------+
| SLOT 1: The Artificer (The Builder / Execution)                             |
| - Context: ~60k                                                            |
| - Action: Executes edits using Emissary/MCP tools based on active tasks.    |
+-----------------------------------------------------------------------------+
```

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
