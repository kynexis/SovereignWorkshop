# Implementation Plan: Sovereign Workshop "Refined Vision"

### Executive Summary

This plan outlines the refactoring and extension of the existing `SovereignWorkshop` application to realize the "Refined Vision" architecture. The primary objectives are to:

1.  **Introduce 'The Librarian'**: A new, dedicated intelligent agent for asynchronous, long-term knowledge stewardship.
2.  **Formalize Weaver-Librarian Orchestration**: Separate high-priority (real-time retrieval) from low-priority (background archival) tasks.
3.  **Implement the 'Genesis Document' Structure**: Enforce the hierarchical knowledge schema within The Librarian's logic.
4.  **Transition to a Distributed Architecture**: Physically separate the "Hot" real-time system (3090) from the "Steward" archival system (3080).
5.  **Implement "Implementer/Observer" Mode**: Create a specialized, dual-agent mode for advanced coding tasks.

---

### Core Architectural & Hardware Assumptions

1.  **System A (Primary / "Hot") - NVIDIA 3090:**
    * This system runs the front-line LLMs and the main `SovereignWorkshopServer`.
    * **Mode 1 (Strategy/Chat):** Runs a single, large LLM instance. This *one* instance is used synchronously by both the **Primary LLM** (for chat) and **The Weaver** (for real-time summarization and context synthesis).
    * **Mode 2 (Implementation):** The Mode 1 LLM is unloaded. Two new models are loaded: **The Implementer** (a specialized coding agent) and **The Observer** (a reasoning/translation agent).

2.  **System B (Secondary / "Steward") - NVIDIA 3080:**
    * This system runs a new, dedicated `Librarian` service.
    * It manages all long-term memory and archival processes.
    * It hosts the **Embedding Model** and the **Librarian Model** (a smaller model sufficient for context comparison).
    * It manages the persistent data stores (`LibrarianDbContext` for metadata and `ChromaDB` for vectors).

---

### Phase 0: Distributed Architecture & API Contract 🚀

**Objective:** Establish the two-service architecture and the asynchronous communication pattern.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **0.1** | **Create Librarian Service** | New `.NET` Project: `SovereignWorkshop.Librarian` | A new, runnable ASP.NET Core Web API project is created in the solution. |
| **0.2** | **Define API Contract** | `LibrarianController.cs`, `WeaverClient.cs` | Define two core endpoints on the Librarian: <br> 1. `POST /api/v1/retrieve` (High-Priority/Sync) <br> 2. `POST /api/v1/intake` (Low-Priority/Async) |
| **0.3** | **Implement Service-to-Service Client** | `SovereignWorkshopServer` (`Program.cs`) | In the main `SovereignWorkshopServer` (System A), register a typed `HttpClient` (`ILibrarianClient`) to communicate with the Librarian API (System B). |
| **0.4** | **Configure Deployment** | `appsettings.json`, Docker (optional) | The Weaver (System A) and Librarian (System B) services are deployed to their respective machines and can communicate over the network. |

---

### Phase 1: The Librarian Service (System B - 3080) 🏛️

**Objective:** Build the intelligent archival service, starting with the foundational data flow and the "Layer 1" rule-based filter.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **1.1** | **High-Priority: Retrieval Endpoint** | `POST /api/v1/retrieve` | Implement the retrieval endpoint as specified in the refined flow. <br> 1. Receives a query string. <br> 2. Generates an embedding for the query (using `Ollama`). <br> 3. Queries `ChromaDB` for *semantically similar chunks*. <br> 4. Uses metadata from the chunks to retrieve the **full, canonical context** (e.g., the full 'Revelation') from the `LibrarianDbContext`. <br> 5. Returns this structured, full context to the `ContextSynthesizer`. |
| **1.2** | **Low-Priority: Intake Endpoint** | `POST /api/v1/intake` | Implement the intake endpoint. It must be asynchronous. <br> 1. Receives the **full text** of the "summary candidate" from the Weaver. <br> 2. **Stores this full text** and its metadata (e.g., links to 'Book' or 'Part') in the `LibrarianDbContext`. This establishes the canonical record *first*. <br> 3. Enqueues the `ID` of this new relational entry for background processing. <br> 4. Returns `202 Accepted` *immediately* to the Weaver. |
| **1.3** | **Background: "Layer 1" Archival & Rule-Based Assessment** | `LibrarianBackgroundService.cs` | Create a hosted background service to process the intake queue. For each new `ID`: <br> 1. **Retrieve & Chunk:** Get the full text from `LibrarianDbContext` and perform chunking. <br> 2. **Embed & Store:** Generate embeddings for each chunk (using `Ollama` / `mxai-embed-large`) and store them in `ChromaDB`, linking them back to the `LibrarianDbContext` `ID`. <br> 3. **"First-Pass" Assessment:** Perform a **code-based, rule-based logic** check (e.g., "get top 10 results; if any score > 0.75, reject"). This is the "Layer 1" filter, *not* an LLM. <br> 4. **Final Decision:** Based *only* on this rule-based assessment, formally "archive" (make searchable) or "reject" the entry. |
| **1.4** | **Genesis Document Data Model** | `LibrarianDbContext.cs` | Implement the `Book`, `Part`, `Doctrine`, `Artifact`, `Revelation` classes and the `DbContext` (using EF Core). <br> > This structured, relational data is the **critical foundation** for the *future* 'Layer 2' LLM, as it provides the hierarchy the LLM will eventually reason over. |
| **1.5** | **(New) Implement 'Layer 2' - LLM Reasoning Service** | `LibrarianDecisionService.cs` | **This is the *next* logical step *after* Phase 1.4 is complete.** <br> 1. Integrate the `7B` 'Librarian Model' (via `Ollama`) into a new service. <br> 2. Modify the Phase 1.3 flow: Candidates that *pass* the "Layer 1" rule-based filter are now sent to this service. <br> 3. The LLM will perform **nuanced, contextual reasoning** (e.g., "Is this a new perspective on an existing 'Artifact'?" or "Is this redundant given its 'Doctrine'?"). <br> 4. The LLM will provide **generative justifications** for its final "Accept" or "Reject" decisions. |

#### Notes to self: 
- 1.1 can be improved via a Text Reranking Model.
- Layer 1 can be improved via picking chunks with highest TF-IDF weight (word frequency).
- Layer 2 can be improved via a "Knowledge Graph".

---

### Phase 2: Refactoring The Weaver (System A - 3090) 🕸️

**Objective:** Modify the existing `SovereignWorkshopServer` to offload memory functions to The Librarian and align with the shared-instance model.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **2.1** | **Refactor `ContextWeaver`** | `ContextWeaver.cs` | **Summarization:** Logic remains. It continues to use the *Primary LLM instance* to generate summaries when the token threshold is met. <br> **Archival:** All direct embedding/`ChromaDB` logic is *removed*. Instead, it makes a "fire-and-forget" call to the Librarian's `POST /api/v1/intake` endpoint. |
| **2.2** | **Refactor `ContextSynthesizer`** | `ContextSynthesizer.cs` | **Retrieval:** All direct `ChromaDB`/`Codex` logic is *removed*. It now makes a synchronous, high-priority HTTP call to the Librarian's `POST /api/v1/retrieve` endpoint. It *waits* for this response before continuing. <br> **Injection:** Logic remains. It uses the context returned by the Librarian to build the prompt for the Primary LLM. |
| **2.3** | **Update `ChatRequestHandler`** | `ChatRequestHandler.cs` | Ensure the end-to-end flow correctly orchestrates the refactored services: <br> 1. User prompt received. <br> 2. `ContextSynthesizer` calls `Librarian` for context (high-priority call). <br> 3. `ChatRequestHandler` builds prompt (with context) and sends it to the *shared Primary LLM*. <br> 4. `ContextWeaver` (in parallel or after) summarizes history using the *same LLM* and sends it to the `Librarian` (low-priority call). |

---

### Phase 3: Implementer & Observer Mode (System A - 3090) 💡

**Objective:** Build the specialized coding mode described, leveraging a new `ModeSwitcher` service.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **3.1** | **Create `ModeSwitcher` Service** | New `ModeSwitcherService.cs` | Implement a service that can programmatically command the LLM host (e.g., KoboldCpp API) to: <br> 1. Unload the "Strategy/Chat" LLM. <br> 2. Load the "Implementer" LLM. <br> 3. Load the "Observer" LLM. <br> (This also requires a 'switch back' function). |
| **3.2** | **Implement Observer (Role 1: Translator)** | `ChatRequestHandler.cs` (or new handler) | When in "Implementer Mode," the user's prompt is first routed to the **Observer LLM**. The Observer is prompted to: <br> 1. Analyze the high-level blueprint (the user's prompt). <br> 2. Decompose it into a list of actionable, step-by-step instructions for a coding agent. |
| **3.3** | **Implement Implementer (Coding Agent)** | (New Handler) | The step-by-step instructions from the Observer are fed to the **Implementer LLM**. The Implementer executes these tasks (e.g., writes code, uses tools). |
| **3.4** | **Implement Observer (Role 2: Watcher)** | (New Handler) | The output (tool usage, code, errors) from the Implementer is fed *back* to the **Observer LLM**. The Observer is prompted to: <br> 1. Detect loops, patterns, or errors. <br> 2. Compare the Implementer's actions against the original plan. <br> 3. Provide correctional feedback or confirm task completion. |
