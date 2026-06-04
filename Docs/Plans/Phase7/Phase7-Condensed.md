# Phase 7: Plan/Act Mode & The Autonomous Loop (System A - 3090+3080) 💡 (In Progress)

**Objective:** Implement an asymmetric "Strategist/Observer/Artificer" loop to execute automated refactoring tasks. The primary LLM orchestrates high-level planning, while specialized agent loops handle implementation, verification, and exploration using the Phase 5 tools (Emissary/MCP).

**Hardware Strategy (NVIDIA 3090 + 3080):**
*   **Core Model:** `Qwen3.6-27B` (hosted via `llama-server` with `--parallel 3` to support 3 parallel context slots).
*   **VRAM Efficiency:** By utilizing 3 parallel slots on a single unified model file, `llama-server` leverages prompt caching and shared weights, maximizing VRAM efficiency across the 3090 and 3080.
*   **Context Allocation:** Each of the 3 slots is allocated up to 100k context. 

---

### Parallel Slot Architecture & Agent Roles

Rather than sequentially loading and unloading models, the system maintains three active slots of the same `Qwen3.6-27B` instance, each dedicated to a distinct agent role.

```
       +-------------------------------------------------------+
       |                  User Request / IDE                   |
       +---------------------------+---------------------------+
                                   |
                                   v
+-----------------------------------------------------------------------------+
| SLOT 0: The Strategist (Architect & Planner)                                |
| - Context: ~100k                                                            |
| - Action: Ingests user input, builds High-Level JSON ExecutionBlueprint.     |
+----------------------------------+------------------------------------------+
                                   |
                                   v (Handoff)
+-----------------------------------------------------------------------------+
| SLOT 1: The Observer (PM & Inspector / Transient Coordinator)               |
| - Context: ~100k                                                            |
| - Action: Decomposes Blueprint to TechnicalSteps. Directs Slot 2.           |
| - Validation: Evaluates diffs/build logs. Manages Focus Chain state.        |
+----------------------------------+------------------------------------------+
                                   |                 ^
                        Instructs  |                 | Returns Code/Build Diff
                                   v                 |
+----------------------------------------------------+------------------------+
| SLOT 2: The Artificer (The Builder / Execution Engine)                      |
| - Context: ~100k                                                            |
| - Action: Executes exactly one TechnicalStep using Emissary/MCP tools.      |
| - Mode: Pure function execution ("1 Step + Build" rule).                    |
+-----------------------------------------------------------------------------+
```

---

### 1. Hierarchical Planning & Focus Chain State Machine

To prevent context drift and structural hallucinations during long-running tasks, the system uses a 3-tier hierarchical structure paired with a persistent **Focus Chain**:

1.  **Tier 1: The Strategist (Slot 0):** Receives the initial objective and constructs an `ExecutionBlueprint` (JSON) defining high-level milestones and file scopes.
2.  **Tier 2: The Observer (Slot 1):** Acts as the project manager and validator. It decomposes the active blueprint milestone into 3–5 atomic `TechnicalSteps`.
3.  **Tier 3: The Artificer (Slot 2):** Receives one isolated step at a time, makes edits via the IDE plugin, and runs builds/tests immediately.

#### The Focus Chain Header
To prevent the model from drifting over long execution loops, a structured **Focus Chain State Header** is prepended to the system prompt of both Slot 1 (Observer) and Slot 2 (Artificer) on every turn:

```markdown
## ACTIVE FOCUS CHAIN
[Master Objective] Implement IArchiveService refactor and migrate filesystem permissions.
[Current Scope] SovereignWorkshop.Data/Services
[Progress] 
  - [DONE] 1. Map existing filesystem permissions.
  - [ACTIVE] 2. Create ArchiveMigrationTool.cs.
  - [PENDING] 3. Hook into SovereignMCPServer GitHub tool.
[Blockers] None
```

The **Observer (Slot 1)** is the dynamic owner of this state. As tasks succeed or fail, the Observer updates this header, allowing the conversational middle to be aggressively pruned of raw build logs without losing the project's state.

---

### 2. Transient Subagent Sessions (Context Isolation)

Deep codebase exploration (e.g., recursive searches or reading large configuration files) can quickly balloon context usage, causing "context rot" in the main implementation loop.

To preserve clean contexts for Slot 0 and Slot 2, the system utilizes **Slot 1 (The Observer)** as a transient coordinator:
1.  **Isolation:** When Slot 2 (Artificer) requires architectural discovery (e.g., *"Find where the router configuration is defined"*), the orchestrator directs **Slot 1** to initialize a temporary, read-only session.
2.  **Execution:** Slot 1 runs search, grep, or AST-lookup tools. The resulting raw file chunks and tool outputs accumulate only within Slot 1's temporary context buffer.
3.  **Condensation:** Once the target is located, Slot 1 generates a concise architectural summary (including relevant interface signatures).
4.  **Handoff & Wipe:** This condensed summary is injected into Slot 2's context. Slot 1's temporary history is then wiped, maintaining fresh, low-latency contexts.

---

### 3. Loop Detection & Heuristics

To prevent the agents from entering self-reinforcing loops (such as trying the same failing edit repeatedly), a hybrid validation system is active:

1.  **Edit Entropy (Heuristic):** If a single file path is modified more than 3 times consecutively without a clean build, the orchestrator triggers an automated warning to the Observer.
2.  **Error Recursion (Heuristic):** If the compiler/test engine returns the exact same string-matched error after an edit, the loop is paused.
3.  **LLM Reflection (Self-Correction):** Upon a heuristic trigger, the Observer is prompted with a specialized diagnostic task: *"You have attempted to address this compiler error 3 times. Reflect on why the current approach is failing and outline an alternative strategy."*

---

### 4. Codebase RAG & AST Integration

For planning and discovery phases, standard character-count text chunking is replaced with an **AST-Aware Code RAG (Roslyn-Based)**:
*   **Structural Chunking:** Source code files are split along semantic boundaries (entire classes, method definitions, or interface contracts) rather than hard character limits.
*   **Metadata Enrichment:** Retrieved chunks are tagged with rich metadata:
    *   `FileRelativePath`: `/src/Services/LlamaServerAdapter.cs`
    *   `EntityName`: `LlamaServerAdapter`
    *   `EntityType`: `Class`
    *   `Signatures`: `public async Task<LLMResponse> GetResponseAsync(...)`
    *   `Dependencies`: `[IHttpClientFactory, ILogger, IConfiguration]`
*   **Post-Epic Archiving:** To avoid cluttering the RAG database with temporary, conversational "work-in-progress" summaries, temporary chat state summaries are kept in memory. Upon a successful feature branch merge, the system compiles a single high-fidelity "Implementation Review" and indexes it into the long-term RAG collection.

---

### Phase 7 Task Breakdown & Implementation Matrix

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **7.1** | **Stateful Orchestrator & Slot Manager** | `SovereignWorkshop.Chat` | Implement the orchestrator that manages parallel Slot 0, Slot 1, and Slot 2 endpoints. Handles slot initialization, dynamic context pruning, and routing of messages without relying on a legacy model-switching service. |
| **7.2** | **Handoff Protocol & Focus Chain Engine** | `SovereignWorkshop.Chat` / `FocusChainEngine.cs` | 1. Prompt **Slot 0 (Strategist)** to summarize user requests into a strict JSON `ExecutionBlueprint`. <br>2. Build the state engine that translates this blueprint into a persistent **Focus Chain Header** prepended to Slot 1 & 2 system instructions. |
| **7.3** | **The Observer: PM & Step Decomposer (Slot 1)** | `SovereignWorkshop.Chat` / `ObserverHandler.cs` | Configure Slot 1 to ingest the `ExecutionBlueprint`, decompose milestones into distinct `TechnicalSteps`, coordinate transient search queries, and manage transient subagent history wipes. |
| **7.4** | **The Artificer: Execution Engine (Slot 2)** | `SovereignWorkshop.Chat` / `ArtificerHandler.cs` | Configure Slot 2 to accept a single atomic step + Focus Chain header. Restrict capabilities to focused code writing and tool execution via the Emissary IDE plugin/MCP. Enforce the "1 Step + Build" rule. |
| **7.5** | **The Inspector: Verification & Loop Gating (Slot 1)** | `SovereignWorkshop.Chat` / `ObserverHandler.cs` | 1. Implement diff and build-log verification inside Slot 1. <br>2. Integrate heuristics (Edit Entropy & Error Recursion). <br>3. Connect step updates to the Emissary Rider plugin UI to visualize progress. |
