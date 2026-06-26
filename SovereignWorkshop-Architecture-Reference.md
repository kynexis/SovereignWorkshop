# Sovereign Workshop: System Architecture & Technical Reference

This document provides the system topology, parallel execution model, state management schemas, codebase interrogation protocols, and core domain contracts for the **Sovereign Workshop** platform.

---

## 1. System Topology & Hardware Allocation

The platform is partitioned across two local hardware nodes to separate low-latency execution and real-time editing from background database storage, vector indexing, and embedding computation.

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

### System A (Primary / "Hot" Node) - NVIDIA 3090 + 3080
*   **Services:** `SovereignWorkshop.Server` (Composition Root/Orchestrator) and `SovereignMCPServer` (Local tool protocol).
*   **Inference Engine:** Native `llama-server` hosting **Qwen3.6 27B**.
*   **Inference Configuration:** 2 parallel slots (`-np 2`), each with a **~60k context window** running continuous batching (`-cb`) with 8-bit quantized KV cache (`q8_0`).
*   **User Interface Interface:** SignalR hubs streaming completions using `IAsyncEnumerable<string>` to the web client and the `SovereignEmissary` IDE plugin.

### System B (Secondary / "Steward" Node) - NVIDIA 1080TI
*   **Services:** `SovereignWorkshop.Librarian` (Web API), `ChromaDB` (Vector Store), and `LibrarianDbContext` (Relational metadata).
*   **Archival Agent:** **Qwen3.5 4B** used for structured deduplication, metadata extraction, and archival routing decisions.
*   **Reranker Engine:** **gte-reranker-modernbert-base** hosted via Text Embeddings Inference (TEI) for semantic result scoring.
*   **Embedding Engine:** **bge-large-en-v1.5** hosted via TEI for vector generation.

---

## 2. Parallel Slot Allocation & Handoff Protocol

To isolate interactive user sessions from long-running autonomous execution tasks, the two `llama-server` slots on System A are partitioned into distinct operational planes. Slot 0 is time-multiplexed, allowing the Strategist and the Observer to trade execution context without losing progress.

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
| - Handoff (/commit-plan): Save KV cache to disk → erase slot → Observer.    |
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

### Handoff Mechanics (Save / Restore)
1. **The `/commit-plan` Command:** Triggered by the user or coordinator. The Orchestrator instructs the Slot 0 Strategist session to compile the current chat history and architectural plan into a structured JSON execution blueprint, saved directly to System A as `active_blueprint_state.json`.
2. **Context Archival:** The Strategist's binary KV cache is saved to host storage via `llama-server` snapshot APIs. Slot 0 is then cleared to receive the Observer system instructions and tools.
3. **The `/restore-strategist` Command:** Invoked to return to high-level system design. The active snapshot is rehydrated into Slot 0, allowing the user to resume discussions with the Strategist with zero prompt prefill latency.

---

## 3. State & Context Machinery

To maintain prefix caching on System A's inference slots, system instructions and tool definitions remain completely static. Dynamic updates, such as project objectives, active milestones, and codebase context, are appended at the end of the user prompt using structured XML tags.

```xml
[System Instructions (Static & Cached)]
[Prior Turn Conversational History (Cached)]
[User Message / Goal Instruction]
<focus_chain>
  <objective>Implement IArchiveService refactor.</objective>
  <scope>SovereignWorkshop.Data/Services</scope>
  <milestone id="2" status="Active">
    <description>Create ArchiveMigrationTool.cs and setup DI registration.</description>
    <steps>
      <step id="2.1" status="Completed">Create empty class skeleton.</step>
      <step id="2.2" status="Active">Implement concrete mapping of ArchiveMigrationTool methods.</step>
      <step id="2.3" status="Pending">Register IArchiveService in DependencyInjection.cs.</step>
    </steps>
  </milestone>
  <blockers>None</blockers>
</focus_chain>

<context>
<!-- Roslyn-parsed syntax trees, class structures, or System B conceptual memories -->
</context>
```

### The State Card (`ActiveBlueprintState`)
The operational state of an active execution loop is tracked in a single structured JSON document on System A, avoiding the need to query or update the vector store during active file edits.

```csharp
namespace SovereignWorkshop.Core.Domain;

public class ActiveBlueprintState
{
    public Guid BlueprintId { get; set; }
    public string MasterObjective { get; set; } = string.Empty;
    public string TargetProject { get; set; } = string.Empty;
    public List<string> FileScopes { get; set; } = new();
    public HashSet<string> DirtyFiles { get; set; } = new();
    
    // Pre-Flight Grounding Fields
    public bool IsGrounded { get; set; } = false;
    public List<string> PreFlightFrictionNotes { get; set; } = new();
    public List<string> ObserverSuggestedAdjustments { get; set; } = new();
    
    // Dynamic execution tracking
    public List<StateMilestone> Milestones { get; set; } = new();
    public List<ActiveBlocker> IdentifiedBlockers { get; set; } = new();
    public string CurrentStepNotes { get; set; } = string.Empty;
    
    // Safety tracking
    public int EditEntropyCounter { get; set; } = 0;
    public string? LastModifiedFilePath { get; set; }
    public string? LastCompilerErrorMessage { get; set; }
    public int SameErrorRecursionCount { get; set; } = 0;
    
    // Escape Hatch
    public bool RequiresHumanIntervention { get; set; } = false;
}

public class StateMilestone
{
    public int Order { get; set; }
    public string Description { get; set; } = string.Empty;
    public MilestoneStatus Status { get; set; } = MilestoneStatus.Pending;
    public string ExecutionNotes { get; set; } = string.Empty;
    public List<TechnicalStep> Steps { get; set; } = new();
}

public class TechnicalStep
{
    public int StepOrder { get; set; }
    public string Description { get; set; } = string.Empty;
    public StepStatus Status { get; set; } = StepStatus.Pending;
    public List<string> TargetFilePaths { get; set; } = new();
    public string VerificationConstraint { get; set; } = string.Empty; 
}

public class ActiveBlocker
{
    public string Code { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
```

---

## 4. Codebase Interrogation & AST Tooling

System A relies on direct AST analysis and regex-based searching of the live disk, preventing sync issues caused by out-of-date vector indices. Codebase structure tools are managed through `SovereignMCPServer`.

### AST Navigation Tools (System A Local)
*   `get_class_structure(relative_path)`: Uses Microsoft Roslyn AST parsing to extract namespaces, class definitions, public/private fields, property signatures, and method structures, omitting implementation bodies.
*   `get_method_definition(relative_path, method_name)`: Returns the full syntax block of a targeted method, preserving docstrings and structural layout.
*   `find_implementations(interface_name)`: Traces class-inheritance and interface implementation structures across target projects.
*   `run_build()`: Traces compilation issues by invoking `dotnet build` with isolated shared compilation settings (`/p:UseSharedCompilation=false`) to avoid file locks, parsing warning/error outputs into structured formats.

### Transient Exploration Loop (Slot 0 Queue Management)
When the Artificer (Slot 1) needs structural or reference information, it requests an exploration subtask. To protect Slot 1's KV cache from being bloated by raw search results, the Orchestrator intercepts the request and runs it via Slot 0:
1. **Queue Serialization:** The Orchestrator uses a FIFO queue (`SlotQueueManager`) to serialize incoming exploratory requests and prevent access conflicts on Slot 0.
2. **Snapshot and Hijack:** The primary state of the Slot 0 coordinator is saved to memory, and the slot is temporarily initialized with a lightweight codebase exploration context.
3. **Structural Synthesis:** The explorer queries the live filesystem and generates a concise, structured JSON block (limited to **1024–2048 tokens**).
4. **Wipe and Restore:** Slot 0's explorer context is cleared, its primary coordinator state is restored, and the compiled JSON metadata is injected inside the `<context>` tag of the Observer's or Artificer's next execution turn.

```
[Slot 1 Request] ──► [Queue Manager] ──► [Save Slot 0 State] ──► [Run Explorer] ──► [Restore Slot 0 State] ──► [Inject Context to Slot 1]
```

### The Read-Dirty Flag
If a file targeted for structural analysis contains uncompiled code modifications, it is flagged in `DirtyFiles`. The exploration engine automatically falls back to regex-based parsing patterns (`RegexOptions.Compiled | RegexOptions.Multiline`) to bypass AST errors caused by incomplete modifications.

---

## 5. Inner Loop Verification & Rollback Engine

To maintain filesystem stability and avoid IDE-level sync conflicts, the system uses an in-memory lifecycle-aware state manager (`CheckpointManager`) instead of git index manipulation.

```csharp
namespace SovereignWorkshop.Server.Services;

public enum FileOperation
{
    Unchanged,
    Modified,
    Added,
    Deleted
}

public class FileDelta
{
    public string FilePath { get; set; } = string.Empty;
    public FileOperation Operation { get; set; } = FileOperation.Unchanged;
    public string? OriginalContent { get; set; }
}

public interface ISessionStateTracker
{
    Task CacheMilestoneStateAsync(Guid blueprintId, IEnumerable<string> targetFilePaths);
    void TrackFileLifecycle(string filePath, FileOperation operation, string? originalContent);
    Task RevertToCachedStateAsync(Guid blueprintId);
    Task CommitMilestoneAsync(Guid blueprintId);
}
```

### Rollback Lifecycle
*   **The Baseline Cache:** Before the Artificer executes modifications for an active milestone, the paths of all target files are recorded, and their current filesystems and content states are stored as `FileDelta` entries.
*   **File Lifecycle Tracking:** During editing, newly generated files, modified files, and deleted files are flagged with their corresponding `FileOperation` status.
*   **Rollback (`/undo`):** If verification steps or build loops fail and cannot be resolved, the rollback command is processed:
    *   `Added` files are removed from the filesystem.
    *   `Deleted` files are recreated with their baseline content.
    *   `Modified` files are restored to their original values.

---

## 6. Heuristic Safety Guards & Human Intervention

To prevent loop execution from repeating incorrect modification steps or generating unhelpful build retries, System A enforces strict safety boundaries.

```
                      [Artificer Edit Applied]
                                 │
                                 ▼
                     [Build & Heuristics Check]
                                 │
              ┌──────────────────┴──────────────────┐
              ▼                                     ▼
  [Edit Entropy Tracker]                 [Error Recursion Tracker]
              │                                     │
     Is same file modified                  Is compilation error
         > 3 times?                          the same as previous?
              │                                     │
    YES ──────┴──────► [ HALT EXECUTOR ] ◄────── YES│
                              │
                              ▼
               [Route Correction Prompt]
               "Analyze compilation errors and
                suggest a refined strategy."
                              │
                              ▼
                [Observer Retry Iteration]
                              │
               ┌──────────────┴──────────────┐
               ▼                             ▼
        [Build Success]               [Second Failure]
               │                             │
         [Continue Loop]                     ▼
                                     [ ESCAPE HATCH ACTIVATED ]
                                     - State: RequiresHumanIntervention
                                     - Pause System A Execution
                                     - Push Notification to Operator UI
```

1. **Edit Entropy Guard:** Measures edits to a single file path without an intervening successful build compilation. If `counter > 3`, the loop halts, and the state is handed over to the Observer to reassess the change strategy.
2. **Error Recursion Guard:** Compares compiler error signatures using a normalized key (`severity:errorCode:message`), bypassing path, line, and column numbers. If the same error signature is returned three times consecutively, the loop is paused.
3. **The Escape Hatch:** If an alternate strategy suggested by the Observer also fails to build, the orchestrator updates `RequiresHumanIntervention` to `true`, halts automatic execution, and notifies the operator. The operator can make manual edits, update the plan, and select **[Resume Run]** to continue the automated loop.

---

## 7. Domain Models & Core Schemas (`SovereignWorkshop.Core`)

The domain representation of long-term and short-term memory systems in the platform is structured as follows:

```csharp
namespace SovereignWorkshop.Core.Domain;

// Genesis Document Structure (Long-Term Conceptual Knowledge)
public class Book {
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public Guid? CollectionId { get; set; }
    public List<Part> Parts { get; set; } = new();
}

public class Part {
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public List<Section> Sections { get; set; } = new();
}

public class Section {
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public List<Artifact> Artifacts { get; set; } = new();
    public List<Revelation> Revelations { get; set; } = new();
}

public class Artifact {
    public Guid Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public class Revelation {
    public Guid Id { get; set; }
    public string Thought { get; set; } = string.Empty;
    public string Logic { get; set; } = string.Empty;
}

// Session Summary Structure (Short-Term Ephemeral Context)
public class SessionSummary {
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
}
```

---

## 8. Core API Contracts & Retrieval Pipeline

### 1. Synchronous Retrieval Endpoint
*   **Route:** `POST http://<system-b>:5100/api/v1/retrieve`
*   **Payload Schema (`RetrieveRequest`):**
    ```json
    {
      "query": "string",
      "collectionNames": ["session_a82b...", "warm_knowledge_base"],
      "limit": 10
    }
    ```
*   **Output Payload (`RetrieveResponse`):** Returns high-fidelity context chunks ranked and verified by the ModernBERT reranker, optimized for injection inside `<context>` tags.

### 2. Asynchronous Intake Endpoint
*   **Route:** `POST http://<system-b>:5100/api/v1/intake`
*   **Payload Schema (`IntakeRequest`):**
    ```json
    {
      "book": { "Id": "guid", "Title": "System Update", "Parts": [] },
      "collectionId": "guid-string"
    }
    ```
*   **Process:** Immediately records metadata to the SQLite/Postgres DB, returns a `202 Accepted` status, and processes the text chunking, TEI embeddings, and ChromaDB upserts in the background.

---

### Retrieval Pipeline Flow

```
User Query -> Text Embedding -> Semantic Search -> Retrieval of Top-N Chunks -> User Query Synthesis
                                                                                          │
                                                                                          ▼
[Context Injection] ◄── [Reranked Chunks Synthesized] ◄── [Contextual Relevance Ranking] ─┘
```

*   **Synthesis Steps:** Both the *User Query Synthesis* and *Reranked Chunks Synthesized* processing steps are executed by the Qwen3.5 4B model hosted on System B, offloading semantic structuring overhead from System A's primary execution loop.
