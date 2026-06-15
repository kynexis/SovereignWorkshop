# SovereignWorkshop: Phase 7 Architectural Plan

## Master Objective
To transform the SovereignWorkshop into a fully autonomous, multi-agent "operational nexus" capable of executing complex software development tasks through a decoupled, state-aware, and self-correcting autonomous loop.

## Target Project
`SovereignWorkshop` (Primary Focus: Phase 7 Implementation)

## Key Architectural Decisions & Rationale

### 1. Decoupled System Architecture (System A vs. System B)
*   **Decision:** Maintain strict separation between **System A** (Hot/Compute/Interactive) and **System B** (Cold/Storage/Retrieval).
*   **Rationale:**
    *   **System A** hosts the high-latency, high-compute inference engines (Qwen3.6 27B) with continuous batching. Keeping retrieval logic off this node preserves GPU memory for KV cache and inference.
    *   **System B** handles embedding, reranking (ModernBERT), and vector storage (ChromaDB). This prevents I/O bottlenecks from impacting interactive response times.

### 2. The "Transient Explorer" Pattern (Slot 1)
*   **Decision:** Introduce a dedicated **Explorer Slot** (Slot 1) within System A that acts as a read-only context compiler.
*   **Rationale:**
    *   Prevents the **Artificer** (Slot 2, the write engine) from being bogged down by noisy, irrelevant codebase data.
    *   The Explorer performs deep searches and condenses findings into <150 words of metadata before passing them to the Artificer.
    *   **Constraint:** Strict token limits on Explorer synthesis to force brevity and prevent context pollution.

### 3. In-Memory Rollbacks with Git Safety Net
*   **Decision:** Use `Dictionary<string, string>` for transient file state backups during execution milestones, rather than `git stash`.
*   **Rationale:**
    *   **Speed:** Eliminates I/O latency and file-locking issues common with Git operations on Windows.
    *   **Safety:** The last committed Git state remains the ultimate source of truth. In-memory rollbacks are for rapid iteration within a single milestone; if the system crashes, the Git commit protects the baseline.
    *   **Mitigation:** Implement atomic file writes (write to temp -> move) to prevent partial state corruption.

### 4. Focus Chain & Context Sliding Window
*   **Decision:** Inject a condensed `<focus_chain>` XML block into the Artificer's prompt, containing only active/pending milestones.
*   **Rationale:**
    *   Keeps System Instructions static for better KV cache hit rates.
    *   Prevents context window exhaustion by summarizing completed milestones rather than dumping the full blueprint.
    *   The **Observer** (Slot 1) holds the full blueprint state; the Artificer only sees what is immediately relevant.

### 5. Error Recursion Guards
*   **Decision:** Implement `ErrorRecursionTracker` using Levenshtein distance on normalized error messages.
*   **Rationale:**
    *   Prevents the agent from spinning in loops trying to fix symptoms (e.g., toggling imports) rather than root causes.
    *   Normalization strips dynamic data (line numbers, file paths) to match semantic error patterns.

## Proposed Milestones (Phase 7 Implementation)

### Phase 7.1: Infrastructure & State Management
*   **Goal:** Establish the foundational state containers and checkpointing logic.
*   **Tasks:**
    *   Implement `CheckpointManager` for disk-based state persistence.
    *   Define `ExecutionBlueprint` DTO structure.
    *   Build the `SlotQueueManager` integration for async task offloading.

### Phase 7.2: Tooling & Codebase Interaction (Current Focus)
*   **Goal:** Create efficient, low-latency tools for reading and analyzing code.
*   **Tasks:**
    *   Research OpenCode source for efficient `read_chunk` (offset/limit) and `search_symbol` implementations.
    *   Implement **Read-Only Tools** for the Explorer Slot.
    *   Develop symbolic indexing (lightweight regex/AST hybrid) for fast symbol resolution.
    *   Ensure tools return structured errors for LLM parsing.

### Phase 7.3: The Autonomous Loop & Orchestration
*   **Goal:** Connect the Explorer, Artificer, and Observer into a cohesive loop.
*   **Tasks:**
    *   Implement the **Focus Chain Engine** to dynamically inject active milestones.
    *   Build the **Rollback Mechanism** triggered by failure detection.
    *   Integrate **Error Recursion Guards** to halt infinite loops.

### Phase 7.4: Post-Execution Synthesis (The Weaver)
*   **Goal:** Structure learned knowledge for long-term memory.
*   **Tasks:**
    *   Implement the **Weaver** process to convert execution logs into `Book/Part/Section` structures in System B.
    *   Ensure archival decisions are made by the lightweight Qwen3.5 4B model on System B.

## Known Risks and Open Questions

### 1. Context Window Pressure
*   **Risk:** The 27B model on System A has a ~60k context window. If the `<focus_chain>` or tool outputs grow too large, we risk truncation or OOM errors.
*   **Mitigation:** Enforce hard token limits on Explorer synthesis (256 tokens). Implement a sliding window for the Focus Chain (last 3 milestones only).

### 2. Tool Accuracy vs. Latency
*   **Risk:** Over-engineering the Symbol Search tool (e.g., full Roslyn AST analysis) may introduce unacceptable startup latency for every tool call.
*   **Mitigation:** Start with optimized regex/grep-based symbolic search (Phase 7.2). Only move to full AST if ambiguity causes frequent failures.

### 3. Atomicity of File Writes
*   **Risk:** If the system crashes during a multi-file write operation, the codebase may be left in a broken state that doesn't match the in-memory rollback cache.
*   **Mitigation:** Use atomic file operations (write to `.tmp` then `Move`). Log all file changes to a lightweight journal for debugging.

### 4. Slot Coupling
*   **Risk:** Tight coupling between Explorer (Slot 1) and Artificer (Slot 2) could lead to thread pool starvation or blocking WebSocket streams.
*   **Mitigation:** Ensure all inter-slot communication is event-driven or async message-passing. Monitor thread pool usage during heavy search operations.

---
*Status: Ready for Phase 7.2 Implementation (Tooling Research & Development)*