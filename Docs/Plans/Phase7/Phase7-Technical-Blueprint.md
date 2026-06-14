# Phase 7 Technical Blueprint: The Autonomous Loop

## 1. Physical Division of Labor (The Clean Boundary)

To address filesystem synchronization issues and prevent vector database bloat, the responsibilities between System A and System B are explicitly partitioned:

```
┌────────────────────────────────────────────────────────┐          ┌────────────────────────────────────────────────────────┐
│           SYSTEM A: "Hot" Execution Node               │          │         SYSTEM B: "Steward" Knowledge Node             │
├────────────────────────────────────────────────────────┤          ├────────────────────────────────────────────────────────┤
│ • Execution Engine (SovereignWorkshop.Server)          │          │ • Concept & Context API (SovereignWorkshop.Librarian)  │
│ • Parallel Inference slots (Qwen3.6 27B)               │          │ • Long-Term Vector Store (ChromaDB)                    │
│ • Live, deterministic Code Interrogation via AST tools │ ◄──────► │ • Relational Metadata (LibrarianDbContext)             │
│ • Local file system modifications on System A disk     │   HTTP   │ • Models: Qwen3.5 4B (Archival decision-making),       │
│ • Ephemeral State Tracking (active_blueprint_state)    │          │   gte-reranker-modernbert, bge-large-en-v1.5           │
└────────────────────────────────────────────────────────┘          └────────────────────────────────────────────────────────┘
```

*   **System B is Read-Heavy Conceptual Memory:** Contains historical session summaries, architectural guidelines, decision logs, and third-party API documentation. It remains unchanged during the active execution loop.
*   **System A has Absolute Disk Ground Truth:** Runs AST parsing (Roslyn for C#) via local tools exposed through the Model Context Protocol (`SovereignMCPServer`). The active agents query live files directly from disk without vectorizing intermediate edits.

---

## 2. Phase 7 State & Context Machinery

To preserve prompt prefix caching on your `llama-server` parallel slots, **the system instructions and tool definitions must remain static.** Dynamic progress updates, active target files, and RAG context are injected exclusively at the end of the user prompt.

### 2.1 The "State Card" (`ActiveBlueprintState`)
Rather than chunking and vectorizing dynamic session logs during a refactor, the state of the active run is maintained in a single structured JSON file on System A: `active_blueprint_state.json`.

```csharp
namespace SovereignWorkshop.Core.Domain;

public class ActiveBlueprintState
{
    public Guid BlueprintId { get; set; }
    public string MasterObjective { get; set; } = string.Empty;
    public string TargetProject { get; set; } = string.Empty;
    public List<string> FileScopes { get; set; } = new();
    
    // Pre-Flight Grounding Fields
    public bool IsGrounded { get; set; } = false; // True once Slot 1 inspects the disk
    public List<string> PreFlightFrictionNotes { get; set; } = new(); // Populated by Roslyn AST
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
    public bool RequiresHumanIntervention { get; set; } = false; // True if error correction cycles fail repeatedly
}

public class StateMilestone
{
    public int Order { get; set; }
    public string Description { get; set; } = string.Empty;
    public MilestoneStatus Status { get; set; } = MilestoneStatus.Pending; // Pending, Active, Completed, Failed
    public string ExecutionNotes { get; set; } = string.Empty;
    
    // Bounded Execution Granularity
    public List<TechnicalStep> Steps { get; set; } = new();
}

public class TechnicalStep
{
    public int StepOrder { get; set; }
    public string Description { get; set; } = string.Empty;
    public StepStatus Status { get; set; } = StepStatus.Pending; // Pending, Active, Completed, Failed
    public List<string> TargetFilePaths { get; set; } = new();
    
    // Verification instructions parsed during pre-flight or decomposition
    public string VerificationConstraint { get; set; } = string.Empty; 
}

public class ActiveBlocker
{
    public string Code { get; set; } = string.Empty; // e.g., "COMPILER_ERR", "AST_PARSE_FAIL"
    public string Description { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public enum MilestoneStatus
{
    Pending,
    Active,
    Completed,
    Failed
}

public enum StepStatus
{
    Pending,
    Active,
    Completed,
    Failed
}
```

### 2.2 Ephemeral Focus Chain XML Injection
On every agent execution turn (Slots 1 and 2), the Orchestrator reads `active_blueprint_state.json` and constructs a `<focus_chain>` block. This block, along with any retrieved structural or conceptual code blocks, is dynamically appended to the end of the user message payload:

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
      <step id="2.1" status="Completed">Create empty class skeleton and namespace wrapper.</step>
      <step id="2.2" status="Active">Implement concrete mapping of ArchiveMigrationTool methods.</step>
      <step id="2.3" status="Pending">Register IArchiveService in DependencyInjection.cs.</step>
    </steps>
  </milestone>
  <blockers>None</blockers>
</focus_chain>

<context>
<!-- AST structures, interface contracts, or System B conceptual retrieval text -->
</context>
```

---

## 3. Local AST Tooling & Codebase Interrogation

Instead of relying on fuzzy vector lookups to navigate the source code, `SovereignMCPServer` implements semantic-boundary chunking on the live filesystem using **Roslyn AST Parsers** (for C#) or CLI tools like `ast-grep` wrapped as MCP tools.

### 3.1 Metadata-Enriched Codebase Search
The AST MCP Server on System A implements tools such as:
1.  `get_class_structure(relative_path)`: Returns the class definitions, interface declarations, private/public field definitions, and method signatures within a file, omitting long method bodies.
2.  `get_method_definition(relative_path, method_name)`: Extracts only the specified method from its opening brace to its closing brace, retaining any XML documentation.
3.  `find_implementations(interface_name)`: Performs symbol mapping across projects to resolve concrete types.

This provides the exact syntax tree of the code on disk to the LLM, addressing the challenges of out-of-sync vector data and lossy character-count text chunking.

---

## 4. The Pre-Flight Grounding Pipeline (Slot 0 Save/Restore Bridge)

To minimize manual coordination and eliminate multi-turn clarification questions during handoff, the system automates the transition from strategic planning to concrete code execution through a background pre-flight check. This pipeline reconciles high-level architectural assumptions with live codebase realities.

```
 [Strategist (Slot 0) Chat] ──( /commit-plan )──> [1. Strategist Synthesis (Slot 0)]
                                                          │ (In-Session extraction to disk via 27B)
                                                          │ (Save Slot 0 KV cache → erase Slot 0)
                                                          ▼
                                                  [2. Observer Pre-Flight (Slot 0)]
                                                          │ (AST Check vs. Live Files on Disk)
                                                          ▼
                                                  [3. Unified Grounded Blueprint]
                                                    (Presented for execution approval)
```

### 4.1 Step 1: Raw Extraction (The Strategist In-Session Task)
Upon triggering the `/commit-plan` command, the Orchestrator executes a background system prompt override directly inside the **Slot 0 Strategist session** (using the Qwen3.6 27B model).

Because Slot 0 already contains the entire strategic conversation in its active KV cache, the Orchestrator does not need to send context payloads over the network to System B. Instead, it instructs Slot 0 to format its current architectural plan into a structured JSON execution blueprint, which is written directly to an ephemeral blueprint file on System A's disk.

The main conversational log stored in the database remains unpolluted, while the extraction process benefits from the full context of the 27B reasoning model.

### 4.2 Step 2: Automated Pre-Flight Check & Step Decomposition (The Observer)
Before the blueprint is marked active, the Orchestrator saves the Strategist's Slot 0 KV cache to disk, erases Slot 0, then initializes the **Observer (Slot 0)** in the background with a specialized transient system instruction:

> *"You are the Loop Inspector. You have been given a proposed architectural change strategy and a list of target files. Use your Roslyn AST tools to inspect these files on disk. Identify any immediate compiler risks, breaking interface changes, or logical contradictions between the proposed plan and the live code. Summarize your findings as actionable friction notes."*

The Observer queries the live files on System A using its local AST tools. It compares the structural reality of the code on disk against the assumptions made in the plan.

#### Milestone Decomposition Mechanics
During this pre-flight pass, the Observer breaks down each high-level `StateMilestone` in the plan into discrete, atomic `TechnicalStep` entities:
1. **Scope Delineation:** The Observer maps exact file paths to each step (e.g., separating the creation of a helper class from the modification of a shared configuration file).
2. **Constraint Definition:** It defines a single verification assertion for each step (e.g., *"The compiler must resolve references to `SovereignWorkshop.Data.Models.Archive`"*).
3. **Friction Mitigation:** If the Observer detects mismatches—such as database-specific syntax dependencies or legacy interface signatures that violate the proposed abstraction—it documents these discrepancies inside the `PreFlightFrictionNotes`, compiles `ObserverSuggestedAdjustments` within the `ActiveBlueprintState`, and updates the target steps to address the friction points immediately.

### 4.3 Step 3: Unified Handoff Presentation
The compiled state is marked as `Staged` and displayed in the user interface as a **Grounding Delta Report**. The operator can review the whiteboard plan, the friction points identified by the Observer, and the suggested adjustments before authorizing the run. This mitigates early-phase execution errors.

---

When the executing agent (Slot 1 - Artificer) requires structural context regarding dependencies or class hierarchies, it must avoid executing deep file searches within its own conversational thread. Doing so bloats Slot 1's KV cache, impacting attention performance and increasing processing latency.

Instead, the Orchestrator runs a **Transient Explorer Subtask** on Slot 0. To protect the main Observer/Inspector's long-term coordination memory from being polluted by raw search results, the Orchestrator implements an in-memory **Context Swapping and Queue Management** routine.

```
                                  [Artificer Slot 1 Context Requests]
                                                   │
                                                   ▼
                                       [FIFO Request Queue]
                                                   │
                                                   ▼
       Primary Slot 0 State             [Slot 0 Queue Manager]            Transient Exploration Run
┌─────────────────────────────────┐                │                  ┌─────────────────────────────────┐
│ • Main Inspector Context        │                │                  │ • Clean system prompt           │
│ • Active Blueprint State        │ ──┐            │              ┌──►│ • Access to Read-Only search    │
│ • Progress & Milestones         │   │            │              │   │   & Roslyn AST tools            │
└─────────────────────────────────┘   │            │              │   └─────────────────────────────────┘
                                      │            ▼              │                    │
                                      ▼ Caches to Host RAM / DB   │                    ▼ Ingests file tree,
                              ┌──────────────┐                   │             bloats transient VRAM
                                │ Orchestrator │ ──[ Hijacks Slot ]┘                    │
                                └──────────────┘                                        ▼
                                       ▲                                        Outputs structured
                                       │                                        1024-2048 token JSON
                                       │                                                │
                                       │ ──[ Restores Primary Context ]── Wipe Slot 0 ◄─┘
                                       │                                 (Clear VRAM State)
                                       │
                                       ▼
┌─────────────────────────────────┐
│ • Main Inspector Context        │ ──► [ Structured JSON metadata block injected to Artificer Slot 1 ]
│ • Active Blueprint State        │
└─────────────────────────────────┘
```

### 5.1 Slot 0 Queue Management & Liveness Discipline
Because Slot 0 operates in a dual capacity (long-term Inspector orchestration and rapid codebase exploration), the Orchestrator maintains a **FIFO Request Queue** for Slot 0 access:
* **Serialization:** If the Artificer (Slot 2) emits multiple rapid exploratory requests (e.g., querying two interfaces and their structural implementations in quick succession), the Orchestrator serializes these demands into a queue.
* **Mutual Exclusion (Mutex):** During the active execution turn of the Artificer, the Observer's long-term "Inspector" session remains idle. The Orchestrator takes advantage of this idle window to execute queued queries sequentially. This prevents state corruption, deadlocks, and slot-sharing liveness conflicts.

### 5.2 Context Swapping and Hydration Loop

1. **Trigger:** Artificer (Slot 2) outputs a query requirement: `find_dependency: "IAuthenticationService"`.
2. **Context Preservation:** The Orchestrator intercepts this request. It serializes the active "main" Observer conversation history. Rather than capturing raw text and prompting a slow re-evaluation cycle, the Orchestrator leverages the backend's native **KV Cache State Saving** (using the `llama-server` state slot or save/restore APIs). The complete active VRAM state of Slot 1 is serialized to host memory.
3. **Slot Hijacking:** The Orchestrator clears Slot 1's active cache context and initializes a transient exploration session with a clean history and a specific read-only system prompt:
   > *"You are a precise, read-only codebase explorer. Utilize your grep and directory tools to locate the target symbols, and output structural metadata strictly in the defined JSON format. Do not write natural language summaries or code implementation details."*
4. **Transient Execution:** Slot 1 executes the target search tools. Its local VRAM cache expands with raw class structures and search returns.
5. **Structured Synthesis & Wipe:** Instead of natural language prose, the explorer compiles its findings into a highly structured JSON block with a strict limit of **1024 to 2048 tokens**. This structured format guarantees deterministic parsing by the Artificer (Slot 2). Once the output is captured, the Orchestrator wipes Slot 1's VRAM cache.
6. **Context Hydration:** The Orchestrator loads the saved binary KV state back into Slot 1's VRAM. This instantly restores the primary session context at near-zero latency, avoiding a heavy prompt prefill phase.
7. **Injection:** The clean, structured JSON block is injected into Slot 2's user message within `<context>` tags, keeping Slot 2's KV cache focused and free of raw tool logs.

#### Expected Explorer JSON Return Schema
```json
{
  "target_symbol": "IAuthenticationService",
  "resolved_path": "SovereignWorkshop.Core/Interfaces/IAuthenticationService.cs",
  "declaration": "public interface IAuthenticationService",
  "dependencies": [
    {
      "name": "IUserRepository",
      "resolution": "SovereignWorkshop.Core/Interfaces/IUserRepository.cs"
    },
    {
      "name": "ITokenProvider",
      "resolution": "SovereignWorkshop.Core/Interfaces/ITokenProvider.cs"
    }
  ],
  "signatures": [
    "Task<AuthResult> LoginAsync(LoginRequest request);",
    "Task<AuthResult> RefreshTokenAsync(string token);"
  ]
}
```

### 5.3 Read-Dirty Flag & AST Resiliency
If the Artificer is in the middle of modifying a file and has not yet run a build, standard AST tool evaluation on that file may crash or return structural syntax errors. To mitigate this risk:
* The Orchestrator maintains a **Read-Dirty Flag** indicating which files in `FileScopes` contain uncompiled changes.
* If a transient exploration search targets a file flagged as dirty, the Orchestrator passes a metadata flag to the explorer instructing it to fall back to **regex-based pattern matching (grep)** instead of strict Roslyn AST parsing, or blocks the search until the Artificer finishes writing its current semantic block.

---

## 6. The "Inner Loop" Execution Engine (Slot 0 $\leftrightarrow$ Slot 1)

The main autonomous execution is structured around the **Observer (Slot 0)** and the **Artificer (Slot 1)** operating in tandem.

```
       [Strategist (Slot 0)]
                  │
                  ▼ (Generates ExecutionBlueprint via In-Session Task)
                  ▼ (Save KV cache → Erase Slot 0 → Observer takes over)
      ┌────────────────────────┐
      │  active_blueprint_state│
      └────────────────────────┘
                  │
                  ├─────────────────────────────────────────────────┐
                  ▼                                                 ▼
      ┌────────────────────────┐                        ┌────────────────────────┐
      │   Observer (Slot 0)    │ ─────────────────────► │  Artificer (Slot 1)    │
      │  - Evaluates & Steps   │                        │  - Write/Edit Task     │
      │  - Read/Verify Loop    │ ◄───────────────────── │  - Evaluates Changes   │
      └────────────────────────┘                        └────────────────────────┘
```

### 6.1 Handoff, Decomposition, and Loop Sequencing
* **Step 1: Strategist Session (Slot 0):** The user and Strategist design a refactor. Upon a `/commit-plan` command, Slot 0 runs the in-session extraction, saves the Strategist KV cache to disk, then erases Slot 0.
* **Step 2: Verification and Decomposition (Slot 0):** The Observer takes over Slot 0, reads the blueprint, checks out the codebase state, creates `active_blueprint_state.json` initialized to `Pending`, and runs the pre-flight check. It decomposes the active milestone into its sequential `TechnicalStep` components.
* **Step 3: Execution and Bounded Rollback (Slot 1):**
  The Artificer receives the current `TechnicalStep` definition, the `<focus_chain>`, and any necessary `<context>` blocks generated by the exploration subtasks. It outputs the file modification command. The Artificer runs on Slot 1 while the Observer coordinates on Slot 0.

  Because verification is scoped to individual `TechnicalStep` units rather than entire milestones:
    * The rollback engine captures file states prior to each individual step.
    * If the Artificer makes structural errors during a step, only the modifications for that specific step are rolled back, keeping the previously completed steps within the milestone intact. This limits the "blast radius" of complex refactoring failures.

### 6.2 The In-Memory Checkpoint & Rollback Engine

To avoid Windows file-lock exceptions, IDE sync conflicts, and complex git index states, the system manages rollbacks without relying on external git operations. Instead, it utilizes an in-memory state tracker managed directly by the Orchestrator.

To accurately handle refactoring tasks where files are created, renamed, or deleted, the rollback engine tracks specific **File Lifecycles** rather than simple file-text mapping.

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
    public string? OriginalContent { get; set; } // Null if the file was newly created (Added)
}

public interface ISessionStateTracker
{
    // Evaluates files and captures baseline state before modifications run
    Task CacheMilestoneStateAsync(Guid blueprintId, IEnumerable<string> targetFilePaths);
    
    // Evaluates current disk state vs. baseline and records file deletions, creations, or modifications
    void TrackFileLifecycle(string filePath, FileOperation operation, string? originalContent);
    
    // Instantly restores the filesystem state using recorded FileDeltas
    Task RevertToCachedStateAsync(Guid blueprintId);
    
    // Clears the active delta cache upon successful milestone completion & compilation
    Task CommitMilestoneAsync(Guid blueprintId);
}
```

*   **The Pre-Milestone Cache:**
    Before the Artificer (Slot 2) applies its first edit for an active milestone, the Orchestrator identifies the target files. It records their current existence and reads working string contents into a dictionary of `FileDelta` objects.
*   **Milestone + Build Execution:**
    The Artificer is allowed to execute multiple file edits (creating new files or deleting outdated targets) to fulfill the current milestone. The state tracker records these events under the appropriate `FileOperation` status. Once the milestone's logic is fully applied, the Orchestrator halts execution and runs a compiler check (e.g., `dotnet build --no-restore -clp:ErrorsOnly`).
*   **The `/undo` Lifecycle Restoration:**
    If compilation fails and the Artificer cannot resolve the errors within the allowed retry limit, the Orchestrator triggers an automatic rollback. It iterates through the cached `FileDelta` items:
    *   **Added:** The system deletes the newly created file from disk.
    *   **Deleted:** The system recreates the file on disk, restoring its baseline content.
    *   **Modified:** The system overwrites the file with its original baseline content.
        This lifecycle-aware restoration resets the filesystem back to its working state without orphaned files or residual compilation artifacts.

---

## 6.3 Heuristic-Driven Safety Guards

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
                     "You have hit the safety limits.
                      Reflect on why this approach is
                      failing and alter the strategy."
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

*   **Edit Entropy Tracker:** Tracks successive modifications to a single path without an intervening compiler pass success. If `counter > 3`, the orchestrator locks execution and directs the Observer to rewrite the implementation step.
*   **Error Recursion Tracker:** Matches compiler error strings using string distance metrics (such as Levenshtein Distance). If the same compilation error occurs 3 times sequentially, the Artificer is paused, and the error history is escalated to the Observer to identify potential design flaws.

### 6.4 Explicit UI Escape Hatch
If structural issues (such as missing NuGet packages, configuration parameters, or OS-level file restrictions) prevent the Observer and Artificer from resolving a compilation failure after a second strategy re-routing, the system triggers the escape hatch:
1.  The Orchestrator changes the `RequiresHumanIntervention` flag in `active_blueprint_state.json` to `true`.
2.  System A's execution engine is paused, freezing the in-memory checkpoint and state record in its last stable state.
3.  A notification block is displayed in the Operator UI.
4.  The Operator can enter the Slot 0 Strategist interface, review the logs and active blockers, make manual code or blueprint updates on disk, and select **[Resume Run]** to return the loop to active status.

---

## 7. Post-Epic Archiving Pipeline (Weaver $\rightarrow$ Librarian)

Once the execution loop completes the active milestones successfully, the Weaver compiles the final execution metadata. This ensures that the vector database on System B is kept up-to-date with conceptual patterns without receiving intermediate development history.

```
[System A: Local Run Completes] ──► [Weaver Compiles Post-Mortem Book/Part/Section] ──► [POST http://<system-b>:5100/api/v1/intake]
```

The Weaver formats the structural refactoring details into a structured semantic document:

```json
{
  "book": {
    "Title": "Epic Refactoring: Implementation of IArchiveService",
    "Parts": [
      {
        "Title": "Architectural Patterns Implemented",
        "Sections": [
          {
            "Title": "Filesystem Permission Handlers",
            "Content": "We introduced the C# ArchiveMigrationTool.cs class to execute cross-platform file transfers under System A/B topology. This replaces the legacy shell wrappers with type-safe Roslyn definitions.",
            "Artifacts": [
              { "Key": "PrimaryClass", "Value": "SovereignWorkshop.Data.Services.ArchiveMigrationTool" }
            ]
          }
        ]
      }
    ]
  },
  "collectionId": "warm_knowledge_base"
}
```

Upon receiving the payload, System B schedules background chunking and TEI embedding generation via the **bge-large-en-v1.5** pipeline.

---

## 8. Refined Phase 7 Implementation Roadmap

```
               PHASE 1 (DONE)                      PHASE 2 (DONE)                        PHASE 3 (DONE)                        PHASE 4 (DONE)
    ┌───────────────────────────────────┐┌───────────────────────────────────┐┌───────────────────────────────────┐┌───────────────────────────────────┐
    │     Focus Engine & AST Tools      ││     Isolated Explorer (Slot 1)    ││    Inner Loop Orchestrator        ││      Weaver & Post-Epic Arch      │
    ├───────────────────────────────────┤├───────────────────────────────────┤├───────────────────────────────────┤├───────────────────────────────────┤
    │ [x] active_blueprint_state schema ││ [x] SlotQueueManager routing setup││ [x] Build Milestone Decomposer    ││ [x] Hybrid error classifier       │
    │ [x] XML Focus Chain Injector      ││ [x] Implement binary KV Cache Save││ [x] Implement "Step + Build" engine ││ [x] Observer error analysis       │
    │ [x] C# Roslyn MCP tools           ││ [x] Implement Read-Dirty grep     ││ [x] Implement FileDelta Lifecycle ││ [x] Safety monitor hard halts     │
    │ [x] /commit-plan extraction       ││ [x] Build Pre-Flight Grounding    ││ [x] Hook up Entropy & Escape Hatch││ [x] ExecutionArchiver + Book pkg  │
    └───────────────────────────────────┘└───────────────────────────────────┘└───────────────────────────────────┘└───────────────────────────────────┘
 ```

### Pillar 7.1: Blueprint Handoff & Focus Chain Engine ~~(DONE)~~
* **Task 7.1.1:** ~~Define `ActiveBlueprintState` schema in `SovereignWorkshop.Core.Domain`, incorporating `IsGrounded`, `PreFlightFrictionNotes`, `ObserverSuggestedAdjustments`, `TechnicalStep` schemas, and the `RequiresHumanIntervention` flag.~~
* **Task 7.1.2:** ~~Implement `FocusChainEngine.cs` inside `SovereignWorkshop.Server`. Develop a serialization pipeline that parses active milestones along with their nested technical steps, and formats them into an XML prompt chunk to be injected at the end of incoming messages.~~
* **Task 7.1.3:** ~~Build local AST interrogation APIs inside `SovereignMCPServer`. Use Roslyn syntax mapping to resolve class interfaces and signatures dynamically, bypassing vector database usage.~~
* **Task 7.1.4:** ~~Create a `/commit-plan` command in the Server orchestrator that triggers an in-session system override in Slot 0, extracts the execution blueprint directly to the disk, and initializes the `ActiveBlueprintState`.~~

**Implementation Notes (Phase 1):**
- `ActiveBlueprintState` lives in `SovereignWorkshop.Core/Domain/ActiveBlueprintState.cs` with `StateMilestone`, `TechnicalStep`, `ActiveBlocker`, `MilestoneStatus`, `StepStatus` in `StateMilestone.cs`.
- `FileDelta`, `FileOperation`, `ISessionStateTracker` in `FileDelta.cs`.
- `FocusChainEngine` reads `./active_blueprint_state.json` on every turn, builds `<focus_chain>` XML, and injects via `turnContextChunks` in `ChatRequestHandler` — flows through existing `<context>` injection pipeline. Returns `null` when no blueprint exists (zero overhead).
- `/commit-plan` detected in `ChatRequestHandler.StreamClientRequestAsync` after Ack yield. Sends single-shot extraction prompt to Slot 0 (leverages existing KV cache). Writes `active_blueprint_state.json` to disk. Yields status tokens, then `yield break` — no DB persistence.
- 3 Roslyn AST tools (`get_class_structure`, `get_method_definition`, `find_implementations`) in `SovereignMCPServer/Tools/AST/`, registered via `McpToolManager.GetBuiltInTools()`.
- `Microsoft.CodeAnalysis.CSharp` v4.14.0 already referenced; was unused before this work.

### Pillar 7.2: The Observer: Isolated Explorer & Milestone Decomposer (Slot 1) ~~(DONE)~~
* **Task 7.2.1:** ~~Implement `SlotQueueManager` logic in System A to target specific slot IDs (`-np 2` indices: Slot 0, Slot 1) when sending queries, including a serialization queue for handling rapid, concurrent explorer context requests.~~
* **Task 7.2.2:** ~~Build out the `ObserverHandler.cs` transient subagent task runner. Implement binary **KV Cache State Saving** support using slot-level saving APIs to avoid prompt re-evaluation delays during context restoration. On `/commit-plan`, Strategist KV state is saved, Slot 0 erased, then Observer takes over Slot 0. Set the explorer output payload limit to a 1024-2048 token structured JSON block.~~
* **Task 7.2.3:** ~~Add the **Read-Dirty Flag** check inside the explorer. Force transient searches to fall back to regex/grep parsing when querying a file currently containing uncompiled changes.~~
* **Task 7.2.4:** ~~Implement the `PreFlightGrounding` loop within `ObserverHandler.cs`. Before setting milestones to `Active`, run a diagnostic turn using Slot 1's local AST tools against the extracted `FileScopes` to populate `PreFlightFrictionNotes`, generate the `TechnicalStep` decomposition sequence, and catalog `ObserverSuggestedAdjustments`.~~

**Implementation Notes (Phase 2):**
- `ISlotQueueManager.EnqueueWithResultAsync<T>` added to `SovereignWorkshop.Core/ISlotQueueManager.cs` and implemented in `SlotQueueManager.cs` via `TaskCompletionSource<T>` — wraps a `Func<CancellationToken, Task<T>>` into the channel's `Func<CancellationToken, Task>` signature, allowing the caller to await a typed result while maintaining per-slot serialization.
- `SlotQueuedLLMClient` in `SovereignWorkshop.Server/Services/SlotQueuedLLMClient.cs` — decorator around `ILLMClient`. On `GetResponseAsync`, checks `PromptSettings.SlotId`; if set, enqueues through `SlotQueueManager.EnqueueWithResultAsync` for that slot. Passes through `StreamChatAsync` and `CountTokensForMessagesAsync` without queuing. Registered in `Program.cs` wrapping the `LlamaServerAdapter`, so all consumers automatically get per-slot serialization.
- `ISlotStateManager` in `SovereignWorkshop.Core/Interfaces/ISlotStateManager.cs` — three methods: `SaveSlotStateAsync`, `LoadSlotStateAsync`, `ResetSlotAsync`. Implemented by `LlamaServerAdapter` using llama-server's slot-action endpoints: `POST /slots/{id}?action=save`, `POST /slots/{id}?action=restore`, `POST /slots/{id}?action=erase`. Binary KV state files are managed by llama-server on disk (configured via `LlamaServer:Local:SlotSavePath` in `appsettings.json`, default `./slot-snapshots`). OS page cache keeps snapshots hot in RAM.
- `ObserverHandler` in `SovereignWorkshop.Server/Services/ObserverHandler.cs` — implements `IObserverHandler`. `RunExplorerAsync`: saves KV state → erases slot → runs `AgenticExecutor` loop with read-only explorer system prompt → parses structured JSON → erases transient state → returns `ExplorerResult`. Output limited to 2048 tokens. `RunPreFlightGroundingAsync`: builds grounding prompt from `FileScopes` and `Milestones` → saves primary context → runs `AgenticExecutor` on Slot 1 with AST tools → parses JSON result into `PreFlightFrictionNotes`, `ObserverSuggestedAdjustments`, and refined `TechnicalStep` decomposition → sets `IsGrounded = true` → writes updated state to disk → restores primary context.
- `DirtyFiles` added to `ActiveBlueprintState` as `HashSet<string>`. Pre-flight grounding prompt includes dirty file section instructing the Observer to use `grep_file` instead of AST tools for those paths. Grep fallback patterns (`ClassPattern`, `InterfacePattern`, `MethodPattern`) compiled with `RegexOptions.Compiled | RegexOptions.Multiline`. `ExtractClassStructureFallback` method available for programmatic use.
- `ExplorerResult` and `ExplorerDependency` records in `SovereignWorkshop.Core/Domain/ExplorerResult.cs`. `PreFlightResult` record in `SovereignWorkshop.Core/Interfaces/IObserverHandler.cs`.
- `/commit-plan` in `ChatRequestHandler` saves Strategist KV state to disk, erases Slot 0, then fires async pre-flight grounding via `Task.Run`. Yields "Starting pre-flight grounding on Slot 0..." token, then `yield break`. Background task pushes SignalR `PreFlightComplete` or `PreFlightError` events to the session group.
- `/restore-strategist` in `ChatRequestHandler` loads the Strategist snapshot from disk back into Slot 0, restoring the pre-extraction conversation context.
- `ChatHandlerFactory` updated to accept optional `IObserverHandler` parameter (defaults to `Mock.Of<IObserverHandler>()`). All 154 tests pass.

### Pillar 7.3: The Artificer: Execution & Checkpoint Engine (Slot 2) ~~(DONE)~~
*   **Task 7.3.1:** ~~Create `ArtificerHandler.cs` to guide Slot 1's execution turns. Wire file edit tools to apply modifications directly on disk.~~
*   **Task 7.3.2:** ~~Develop `CheckpointManager.cs` implementing `ISessionStateTracker` using the `FileDelta` model to capture added, modified, and deleted files.~~
*   **Task 7.3.3:** ~~Construct the execution loop logic that compiles the project post-edit. If verification fails and retry thresholds are exceeded, execute the `/undo` rollback routine using the cached `FileDelta` operations to revert filesystem state.~~

**Implementation Notes (Phase 3):**
- `CompilerError` and `BuildResult` records in `SovereignWorkshop.Core/Domain/BuildResult.cs`. `CompilerOutputParser.Parse()` uses compiled regex to extract `file(line,col): error CSxxxx: message` patterns from combined stdout/stderr. `CompilerError.GetSignature()` strips file path, line, and column for Levenshtein-free recursion comparison — compares only `severity:errorCode:message`.
- `RunBuild` MCP tool in `SovereignMCPServer/Tools/Build/RunBuild.cs` — runs `dotnet build --no-restore /p:UseSharedCompilation=false -clp:ErrorsOnly` via `Process.Start`. Shared compilation disabled to prevent file locks across concurrent builds. 60s timeout. Returns `BuildResultDto` with structured errors, warnings, and duration. Registered in `McpToolManager.GetBuiltInTools()`. Corresponding DTOs (`RunBuildArgs`, `CompilerErrorResult`, `BuildResultDto`) added to `McpDtos.cs`.
- `CheckpointManager` in `SovereignWorkshop.Server/Services/CheckpointManager.cs` — implements `ISessionStateTracker`. In-memory `ConcurrentDictionary<Guid, List<FileDelta>>` keyed by `BlueprintId`. `CacheMilestoneStateAsync`: reads current disk contents for each target file, records as `Modified` with `OriginalContent`. `TrackFileLifecycle`: records new/modified/deleted files during execution. `RevertToCachedStateAsync`: iterates deltas — deletes `Added`, restores `Deleted`/`Modified` with original content. `CommitMilestoneAsync`: clears the delta cache. Registered as singleton in `Program.cs`.
- `IArtificerHandler` in `SovereignWorkshop.Core/Interfaces/IArtificerHandler.cs` — three methods: `ExecuteMilestoneAsync`, `ExecuteFullBlueprintAsync`, `RollbackMilestoneAsync`. `ExecutionResult` record returns success, error, final state, and milestone counts.
- `ArtificerHandler` in `SovereignWorkshop.Server/Services/ArtificerHandler.cs` — implements `IArtificerHandler`, targets Slot 1. `ExecuteMilestoneAsync`: loads blueprint → sets milestone `Active` → caches baseline via `CheckpointManager` → iterates `TechnicalStep` → for each step, builds prompt with `FocusChainEngine` XML → runs `AgenticExecutor` on Slot 2 with file edit + AST + `run_build` tools (max 20 iterations) → tracks dirty files and edit entropy → parses build results from tool output → on build failure, checks error recursion → retries once with error feedback → on retry failure, marks step `Failed`. Safety guards: `EditEntropyCounter > 3` halts execution; `SameErrorRecursionCount >= 3` halts and may trigger escape hatch; secondary failure sets `RequiresHumanIntervention = true`. All state changes written to `active_blueprint_state.json`. SignalR events broadcast: `MilestoneStarted`, `StepStarted`, `StepCompleted`, `BuildSucceeded`, `BuildFailed`, `StepRolledBack`, `SafetyHalt`, `MilestoneCompleted`, `ExecutionStarted`, `ExecutionComplete`, `ExecutionFailed`.
- `/execute-plan` in `ChatRequestHandler.StreamClientRequestAsync`: validates blueprint exists, is grounded, and has no human intervention required. Fires async `ExecuteFullBlueprintAsync` via `Task.Run`. Yields summary token, then `yield break`. Background task broadcasts `ExecutionComplete` or `ExecutionFailed`/`ExecutionError` via SignalR.
- `/undo` in `ChatRequestHandler.StreamClientRequestAsync`: loads blueprint, calls `RollbackMilestoneAsync`, yields confirmation token.
- `ChatHub.StartExecution(sessionId, blueprintId)` — new SignalR method for UI-triggered execution. Same validation as `/execute-plan`. Fires async, returns `ExecutionStarted` event immediately. Progress streamed via SignalR events.
- `ChatHandlerFactory` updated to accept optional `IArtificerHandler` parameter (defaults to `Mock.Of<IArtificerHandler>()`). All 199 tests pass (166 existing + 33 new).

### Pillar 7.4: The Inspector: Loop Control & Post-Epic Archiving (Slot 1) ~~(DONE)~~
*   **Task 7.4.1:** ~~Write validation loops that analyze compiler error strings against active safety constraints in `ObserverHandler.cs`.~~
*   **Task 7.4.2:** ~~Implement safety monitors for Edit Entropy and Error Recursion. If secondary error-routing cycles fail, trigger the `RequiresHumanIntervention` escape hatch to pause System A and alert the operator.~~
*   **Task 7.4.3:** ~~Develop the finalization routine using the `Weaver` interface, packaging the resolved milestones into a structured `Book` payload and executing a POST request to System B's `/api/v1/intake` endpoint.~~

**Implementation Notes (Phase 4):**
- `ErrorAnalysisResult` and `ErrorClassification` enum in `SovereignWorkshop.Core/Domain/ErrorAnalysisResult.cs`. `ErrorClassification` values: `Tactical` (syntax, using, null ref), `Structural` (interface mismatch, inheritance), `Environmental` (packages, config), `Unknown`. Fields: `SuggestedStrategy`, `AffectedFiles`, `Confidence` (0-1), `EscalatedToLLM`, `LLMNotes`.
- `CompilerErrorClassifier` in `SovereignWorkshop.Core/Services/CompilerErrorClassifier.cs` — heuristic, deterministic classifier. Static `Dictionary<string, (Classification, Strategy, Confidence)>` maps ~30 known CS#### codes to strategies and confidence scores. `Classify(List<CompilerError>)`: matches each error code; if any match is `Structural`, classifies as `Structural` (escalate to LLM); if all `Tactical` with `Confidence >= 0.85`, returns immediately; otherwise returns `Unknown` (escalate to LLM). Extracts `AffectedFiles` from `CompilerError.FilePath`. No LLM dependency; zero latency for known patterns.
- `IObserverHandler.AnalyzeErrorsAsync` added to interface. `ObserverHandler.AnalyzeErrorsAsync`: Step 1 — heuristic pass via `CompilerErrorClassifier.Classify()`. If `Tactical` with `Confidence >= 0.85`, returns immediately (no LLM call). Step 2 — LLM escalation: saves Slot 1 KV state → erases slot → runs `AgenticExecutor` with error context + AST tools → parses structured JSON into `ErrorAnalysisResult` → resets transient state. On LLM exception, returns heuristic fallback. Registered with `CompilerErrorClassifier` dependency in constructor.
- `ArtificerHandler` safety monitors hard-wired: `EditEntropyCounter > 3` now **halts** step execution (was warning-only). Routes to `ObserverHandler.AnalyzeErrorsAsync()` → retries once with Observer's suggested strategy → on retry failure, marks step `Failed`. `SameErrorRecursionCount >= 3` **halts** and routes to Observer → retries once with Observer's strategy → on secondary failure, sets `RequiresHumanIntervention = true`, adds `ActiveBlocker("ERROR_RECURSION")`, broadcasts `EscapeHatchActivated`. New SignalR events: `ErrorAnalyzed`, `ObserverCorrectionApplied`, `EscapeHatchActivated`.
- `ArchivalResult` in `SovereignWorkshop.Core/Domain/ArchivalResult.cs`. `IExecutionArchiver` in `SovereignWorkshop.Core/Interfaces/IExecutionArchiver.cs`.
- `ExecutionArchiver` in `SovereignWorkshop.Server/Services/ExecutionArchiver.cs` — implements `IExecutionArchiver`. `ArchiveExecutionAsync`: builds `GenesisBookDto` from `ActiveBlueprintState` → serializes to JSON → `ILibrarianClient.IntakeAsync()` → POST `/api/v1/intake`. Book structure: Part 1 "Execution Summary" (outcome, milestone counts), Part 2 "Pre-Flight Analysis" (friction notes, observer adjustments), Part 3 "Technical Changes" (per-milestone: files, steps, verification), Part 4 "Blockers and Lessons" (identified blockers). Collection name configurable via `ExecutionArchiver:CollectionName` (default `warm_knowledge_base`).
-  Auto-archive: `ArtificerHandler.ExecuteFullBlueprintAsync` fires async archiving via `Task.Run` on success when `ExecutionArchiver:AutoArchiveOnSuccess` is `true` (default). Broadcasts `ArchivingStarted`, `ArchivingComplete`, or `ArchivingFailed` via SignalR.
- `/archive-execution` in `ChatRequestHandler`: loads blueprint → fires async archiving → yields status. `/resume-execution`: clears `RequiresHumanIntervention`, resets safety counters, clears blockers, yields confirmation.
- `ChatHandlerFactory` updated to accept optional `IExecutionArchiver` parameter (defaults to `Mock.Of<IExecutionArchiver>()`). `ArtificerHandlerTests` wrapped in `[Collection("ArtificerHandlerCollection")]` to serialize tests sharing `active_blueprint_state.json`. All 226 tests pass (199 existing + 27 new).