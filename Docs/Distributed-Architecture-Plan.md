# Implementation Plan: Sovereign Workshop "Refined Vision"

### Executive Summary

This plan outlines the refactoring and extension of the existing `SovereignWorkshop` application to realize the "Refined Vision" architecture. The primary objectives are to:

1.  **Introduce 'The Librarian'**: A new, dedicated intelligent agent for asynchronous, long-term knowledge stewardship.
2.  **Formalize Weaver-Librarian Orchestration**: Separate high-priority (real-time retrieval) from low-priority (background archival) tasks.
3.  **Implement the 'Genesis Document' Structure**: Enforce the hierarchical knowledge schema within The Librarian's logic.
4.  **Transition to a Distributed Architecture**: Physically separate the "Hot" real-time system (3090) from the "Steward" archival system (3080).
5.  **Implement "Artificer/Observer" Mode**: Create a specialized, dual-agent mode for advanced coding tasks.

---

### Core Architectural & Hardware Assumptions

1.  **System A (Primary / "Hot") - NVIDIA 3090 + 3080:**
    * This system runs `SovereignWorkshop.Server`, `SovereignWorkshop.Chat`, `SovereignWorkshop.Weaver`, `SovereignWorkshop.Illuminator`, and `SovereignMCPServer`.
    * **Attachment Processing:** (3080) Qwen3-VL-4B (Illuminator) is used for local image processing. The description is then sent to the `ContextSynthesizer` for retrieval.
    * **Mode 1 (Strategy/Chat):** (3090) Runs a single, large LLM instance. This *one* instance is used synchronously by both the **Primary LLM** (for chat) and **The Weaver** (for real-time summarization and context synthesis) and **The Synthesizer** (for retrieval).
    * **Mode 2 (Implementation):** (3090) The Mode 1 LLM is unloaded. Two new models are loaded: **The Artificer** (a specialized coding agent) and **The Observer** (a reasoning/translation agent).

2.  **System B (Secondary / "Steward") - NVIDIA 1080TI :**
    * This system runs the `SovereignWorkshop.Librarian` service.
    * It manages all long-term memory and archival processes.
    * It hosts the **Embedding Model** and the **Librarian Model** (a smaller model sufficient for context comparison).
    * It manages the persistent data stores (`LibrarianDbContext` for metadata and `ChromaDB` for vectors).

---

### Phase 0: Distributed Architecture & API Contract 🚀 - COMPLETED

**Objective:** Establish the two-service architecture and the asynchronous communication pattern.

| Task ID | Task Description | Key Components                                    | Acceptance Criteria                                                                                                                                     |
| :--- | :--- |:--------------------------------------------------|:--------------------------------------------------------------------------------------------------------------------------------------------------------|
| **0.1** | **Create Librarian Service** | New `.NET` Project: `SovereignWorkshop.Librarian` | A new, runnable ASP.NET Core Web API project is created in the solution.                                                                                |
| **0.2** | **Define API Contract** | `LibrarianController.cs`, `WeaverClient.cs`       | Define two core endpoints on the Librarian: <br> 1. `POST /api/v1/retrieve` (High-Priority/Sync) <br> 2. `POST /api/v1/intake` (Low-Priority/Async)     |
| **0.3** | **Implement Service-to-Service Client** | `SovereignWorkshop.Server` (`Program.cs`)         | In the main `SovereignWorkshop.Server` (System A), register a typed `HttpClient` (`ILibrarianClient`) to communicate with the Librarian API (System B). |
| **0.4** | **Configure Deployment** | `appsettings.json`, Docker (optional)             | The Weaver (System A) and Librarian (System B) services are deployed to their respective machines and can communicate over the network.                 |

---

### Phase 1: The Librarian Service (System B - 1080TI ) 🏛️ - COMPLETED (Refinements not yet implemented)

**Objective:** Build the intelligent archival service, starting with the foundational data flow and the "Layer 1" rule-based filter.

| Task ID | Task Description | Key Components | Acceptance Criteria                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| :--- | :--- | :--- |:--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **1.1** | **High-Priority: Retrieval Endpoint** | `POST /api/v1/retrieve` | Implement the retrieval endpoint as specified in the refined flow. <br> 1. Receives a query string. <br> 2. Generates an embedding for the query (using `Ollama`). <br> 3. Queries `ChromaDB` for *semantically similar chunks*. <br> 4. Uses metadata from the chunks to retrieve the **full, canonical context** (e.g., the full 'Revelation') from the `LibrarianDbContext`. <br> 5. Returns this structured, full context to the `ContextSynthesizer`.                                                                                                                                                                                                                                                    |
| **1.2** | **Low-Priority: Intake Endpoint** | `POST /api/v1/intake` | Implement the intake endpoint. It must be asynchronous. <br> 1. Receives the **full text** of the "summary candidate" from the Weaver. <br> 2. **Stores this full text** and its metadata (e.g., links to 'Book' or 'Part') in the `LibrarianDbContext`. This establishes the canonical record *first*. <br> 3. Enqueues the `ID` of this new relational entry for background processing. <br> 4. Returns `202 Accepted` *immediately* to the Weaver.                                                                                                                                                                                                                                                         |
| **1.3** | **Background: "Layer 1" Archival & Rule-Based Assessment** | `LibrarianBackgroundService.cs` | Create a hosted background service to process the intake queue. For each new `ID`: <br> 1. **Retrieve & Chunk:** Get the full text from `LibrarianDbContext` and perform chunking. <br> 2. **Embed & Store:** Generate embeddings for each chunk (using `Ollama` / `qwen3-embedding-0.6b`) and store them in `ChromaDB`, linking them back to the `LibrarianDbContext` `ID`. <br> 3. **"First-Pass" Assessment:** Perform a **code-based, rule-based logic** check (e.g., "get top 10 results; if any score > 0.75, reject"). This is the "Layer 1" filter, *not* an LLM. <br> 4. **Final Decision:** Based *only* on this rule-based assessment, formally "archive" (make searchable) or "reject" the entry. |
| **1.4** | **Genesis Document Data Model** | `LibrarianDbContext.cs` | Implement the `Book`, `Part`, `Section`, `Artifact`, `Revelation` classes and the `DbContext` (using EF Core). <br> > This structured, relational data is the **critical foundation** for the *future* 'Layer 2' LLM, as it provides the hierarchy the LLM will eventually reason over.                                                                                                                                                                                                                                                                                                                                                                                                                       |
| **1.5** | **(New) Implement 'Layer 2' - LLM Reasoning Service** | `LibrarianDecisionService.cs` | **This is the *next* logical step *after* Phase 1.4 is complete.** <br> 1. Integrate the `8B` 'Librarian Model' (via `Ollama`) into a new service. <br> 2. Modify the Phase 1.3 flow: Candidates that *pass* the "Layer 1" rule-based filter are now sent to this service. <br> 3. The LLM will perform **nuanced, contextual reasoning** (e.g., "Is this a new perspective on an existing 'Artifact'?" or "Is this redundant given its 'Doctrine'?"). <br> 4. The LLM will provide **generative justifications** for its final "Accept" or "Reject" decisions.                                                                                                                                               |

#### Notes to self:
- 1.1 can be improved via a Text Reranking Model.
- Layer 1 can be improved via picking chunks with highest TF-IDF weight (word frequency).
- Layer 2 can be improved via a "Knowledge Graph".

#### Notes on Vector Logic (For Phase 1 Refinement)
- When the Librarian determines a "Merge" or "Append" is necessary, it acts on the Relational DB first (Source of Truth). It then re-chunks the modified book, deletes old vectors, and upserts new vectors to Chroma.

---

### Phase 2: Refactoring The Weaver & Migration Architecture (System A - 3090) 🕸️ - COMPLETED

**Objective:** Modify the existing architecture to offload memory functions to The Librarian. This phase also handles the critical migration of 2M+ tokens of history using a dedicated batching mechanism.

**Key Hardware Constraint:** The Weaver (Qwen 14B) is limited to a **40k context window**.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **2.1** | **Extract Weaver Domain Logic** | **New Project:** `SovereignWorkshop.Weaver`           | Create a new .NET Class Library. <br> 1. Move `ContextWeaver` and `ContextSynthesizer` logic here. <br> 2. **Strict Boundary:** Ensure this project has NO references to `ChromaDB` or `EntityFramework`. It interacts purely via Interfaces (e.g., `ILibrarianClient`). |
| **2.2** | **Refactor `ContextWeaver` (Real-Time)** | `SovereignWorkshop.Weaver` / `WeaverClient.cs`        | **Trigger Logic:** Update trigger threshold to **30k tokens** (leaving buffer for output). <br> **Payload:** The Weaver sends the *raw summary candidate* (structured as a "Book") to the Librarian's `POST /api/v1/intake` endpoint. |
| **2.3** | **Implement "Genesis" Prompt Strategy** | `Docs/WeaverPrompt.md`                                | **Hybrid Schema:** Engineer the system prompt to separate **Artifacts** (Technical Search Anchors) from **Revelations** (Philosophical Wisdom). <br> **Constraint:** Use GBNF Grammar to enforce strict `Book -> Part -> Section` JSON hierarchy. |
| **2.4** | **Create Migration Batching Service** | `SovereignWorkshop.Weaver` / `BatchProcessor.cs`      | Implement the specific migration logic: <br> 1. **Input:** Accepts raw "Volume" files (~250k tokens). <br> 2. **Batching:** Internally splits volume into **25k token chunks** via heuristic counting. <br> 3. **Orchestration:** Sequentially feeds chunks to the Weaver to generate "Book" objects, then forwards them to the Librarian. |
| **2.5** | **Expose Migration Endpoint** | `SovereignWorkshop.Server` / `MigrationController.cs` | Create `POST /api/v1/migration/batch`. <br> This controller endpoint injects the `BatchProcessor` from the new Weaver library to handle the long-running migration process. |
| **2.6** | **Refactor `ContextSynthesizer` (Retrieval)** | `SovereignWorkshop.Weaver` / `ContextSynthesizer.cs`  | **Synchronous Retrieval:** Replace local vector search with a call to `Librarian: POST /api/v1/retrieve`. <br> **Wait Logic:** The Synthesizer must await the Librarian's structured response (canonical context) before returning the context to the Chat Request Handler. |

---

### Phase 3: Solution Restructuring & Backend Migration 🏗️ - COMPLETED

**Objective:** Formally separate the monolithic `SovereignWorkshopServer` into domain-specific libraries and migrate the inference backend from Ollama to `llama-server` (native llama.cpp) to enable GBNF grammars and parallel slot processing.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **3.1** | **Extract Core Definitions** | **New Project:** `SovereignWorkshop.Core` | Create a shared library containing only: <br> 1. **Domain Models:** `Book`, `Part`, `Section`, `Artifact`. <br> 2. **Interfaces:** `IWeaverClient`, `ILibrarianClient`, `IEmbeddingProvider`. <br> 3. **DTOs:** Shared data transfer objects for API communication. |
| **3.2** | **Finalize Weaver Extraction** | `SovereignWorkshop.Weaver` | Ensure the Weaver library (created in Phase 2) is fully decoupled. It must rely on `SovereignWorkshop.Core` interfaces and have **no direct DB access**. |
| **3.3** | **Refactor Chat Logic & Remove Ollama** | `SovereignWorkshop.Chat` | 1. Move `GeminiAdapter` and `OpenAIAdapter` here. <br> 2. **Delete `OllamaAdapter`:** Remove specific Ollama workarounds. <br> 3. **Standardize:** Ensure `OpenAIAdapter` correctly passes the `grammar` parameter in the `extra_body` (or top-level) of the request for `llama-server` compatibility. |
| **3.4** | **Refactor Server (Orchestrator)** | `SovereignWorkshop.Server` | The main Web API becomes the Composition Root: <br> 1. Registers Services from `.Weaver` and `.Chat`. <br> 2. Hosts SignalR Hubs and HTTP Controllers. <br> 3. Manages `Polly` policies. |
| **3.5** | **Infrastructure: Deploy `llama-server`** | **System A (3090) & System B (3080)** | Replace Ollama services with `llama-server` instances. <br> **Crucial Configuration:** <br> * `--cont-batching` (or `-cb`): Enables continuous batching. <br> * `-np 4`: Enables **4 parallel slots**. This allows the Weaver to process background tasks without blocking the main chat (if running on the same instance) or allows the Librarian to handle retrieval + intake simultaneously. <br> * `--n-gpu-layers 99`: Ensure full GPU offload. |

---

### Phase 3.5: Intermission & Clean Up (Current Status) 🧹
**Objective:** Stabilize the transition from legacy workshop to the distributed client-server architecture.
- **System A:** `SovereignWorkshop.Server` (Orchestrator) + `SovereignWorkshop.Chat` (LLM Host) + `SovereignWorkshop.Weaver` (Migration Batcher).
- **System B:** `SovereignWorkshop.Librarian` (Intake + Retrieval) + `LlamaServerEmbeddingProvider` (Embedding Provider).
- **Tasks:**
    - Verification of System A <-> System B communication. COMPLETE
    - Client-side integration. COMPLETE
    - Main Logic Flow Verification COMPLETE
    - Architecture Improvements ONGOING
    - Code Cleanup and Documentation updates. ONGOING
    - Full Migration of history. ONGOING
---

### Phase 4: Local Multi-Modal & Attachment Pipeline (System A - 3080) 🖼️

## Progress: All Phases scaffolded (placeholder logic) and connected with unit tests as well - See Commits Below for Details:

## Commits: 
Initialize SovereignWorkshop.Illuminator project
1. Added initial project structure, including `launchSettings.json`, `appsettings.json`, and `Program.cs` with a basic API setup.
   - Configured Swagger/OpenAPI for API documentation.
   - Set up `.csproj` with target framework `net8.0` and required package references for ASP.NET Core and Swashbuckle.
2. Add IIlluminatorClient interface and FileReference model
   - Introduced `IIlluminatorClient` with `UploadFileAndDescribeAsync` method for handling file uploads and descriptions.
   - Added `FileReference` record to represent file metadata including name, URL, and description.
3. Add UploadController and IlluminatorService for file upload and image description
   - Introduced `UploadController` with a POST endpoint to handle file uploads and generate image descriptions.
   - Added `IlluminatorService` implementing `IIlluminatorService` for interacting with Vision-Language models.
   - Configured application to serve static files and handle uploads under `wwwroot/uploads`.
   - Registered `IIlluminatorService` with `HttpClient` in the DI container.
4. Integrate Illuminator service for file analysis and add attachment descriptions
   - Introduced `IlluminatorClient` for interacting with the Illuminator service to upload files and retrieve descriptions.
   - Updated `AttachmentProcessor` to process file streams using the Illuminator service and store file descriptions in the database.
   - Added `Description` field to `AttachmentEntity` via migration to store file descriptions.
   - Extended `ChatRequestHandler` to include attachment descriptions in context synthesis.
   - Configured Illuminator settings and registered `IIlluminatorClient` in the DI container.
5. Add attachment descriptions parameter to context synthesizer and update tests
   - Updated `ProcessAndInjectContextAsync` method in `IContextSynthesizer` to include a new `attachmentDescriptions` parameter.
   - Refactored `ContextSynthesizerTests` to account for the new parameter in test cases.
   - Updated project file to include a placeholder folder for future functionality (`Illuminator`).
6. Add logging to ChatRequestHandler for context injection verification and extend test utilities
   - Integrated Serilog-based logging into `ChatRequestHandler` for detailed diagnostic information during context injection.
   - Added new mock utilities for `IIlluminatorClient` and `IIlluminatorService` in `SharedMocks`.
   - Updated tests to capture and validate log output during execution.
   - Enhanced project references with Serilog dependencies and `Illuminator` project link.
7. Add tests for IlluminatorService and UploadController
   - Added unit tests for `IlluminatorService` to ensure correct image description functionality.
   - Introduced end-to-end tests for `UploadController` covering file upload and response validation.
   - Introduced `IlluminatorClientTests` to validate file upload and description functionality.
   - Added `AttachmentProcessorTests` to verify processing of data URIs, integration with `IlluminatorClient`, and attachment saving.

---

**Objective:** Overhaul the attachment system to support efficient local processing. Instead of passing heavy Base64 strings to the chat model, a dedicated Vision-Language (VL) model converts visual data into descriptive text. This text is then synthesized with RAG data.

**Hardware Strategy:**
* **The Describer:** A lightweight, high-fidelity VL model (e.g., `Qwen3-VL-4B` or `Qwen3-VL-8B`) running on System A 3080.

| Task ID | Task Description                        | Key Components                                | Acceptance Criteria                                                                                                                                                                                                                             |
| :--- |:----------------------------------------|:----------------------------------------------|:------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **4.1** | **Refactor Storage & Hosting**          | `AttachmentProcessor` / `FileController`      | 1. Stop passing Base64 strings in the internal context object. <br> 2. Save uploaded files to a local `wwwroot/uploads` directory. <br> 3. Generate a local static URL or absolute file path for internal model consumption.                    |
| **4.2** | **Implement "The Illuminator" Service** | `SovereignWorkshop.Illuminator` (New Project) | Create a dedicated service wrapping the VL Model. <br> **Input:** File Path/URL. <br> **Output:** Detailed textual description of the image/document.                                                                                           |
| **4.3** | **Integrate Description Pipeline**      | `AttachmentProcessor`                         | Modify the flow: <br> 1. User uploads file. <br> 2. Processor saves file. <br> 3. Processor *immediately* calls "The Illuminator". <br> 4. The generated description is stored as the `Content` of the attachment in the database.              |
| **4.4** | **Synthesize Description + RAG**        | `ContextSynthesizer`                          | Update the Synthesizer to ingest the *Attachment Description* alongside RAG chunks. <br> **Result:** The Primary LLM receives a prompt containing: "Context from Database: [X]... Context from Attachments: [Image 1 depicts a UML diagram...]" |

---

### Phase 5: The Emissary & IDE Integration (Rider + MCP) 🔌

**Objective:** Bridge the gap between the Workshop and the developer's environment (Rider IDE). This phase focuses on tool exposure and connectivity via the Model Context Protocol (MCP).

**Components:**
* **SovereignEmissary:** A Kotlin-based IntelliJ/Rider Plugin.
* **SovereignMCPServer:** An MCP-compliant server acting as the conduit between the Workshop and the IDE.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.1** | **Establish SovereignEmissary Connection** | `SovereignEmissary` (Kotlin) | The Rider plugin can successfully authenticate and maintain a persistent connection with the Workshop or the MCP Server. |
| **5.2** | **Implement Basic File Operations (Tools)** | `SovereignMCPServer` | Implement the following tools accessible to the LLM: <br> 1. `search_files_by_name(pattern)`: Fuzzy search for filenames. <br> 2. `read_file_content(path)`: Retrieve text content of a specific file. |
| **5.3** | **Implement Advanced Context Tools** | `SovereignMCPServer` / `SovereignEmissary` | 1. `textual_matches(grep_pattern)`: Search for code strings/regex across the project. <br> 2. `get_ast_structure(path)`: Return a simplified Syntax Tree (AST) view of a file. |
| **5.4** | **Tool Registration & Security** | `SovereignWorkshop.Server` | 1. The Workshop recognizes the connected Emissary as a Tool Provider. <br> 2. **Human-in-the-loop:** Any file read request must initially prompt the user for confirmation. |
| **5.5** | **Context Injection** | `SovereignEmissary` | The user can manually highlight code in Rider and "Push to Workshop," injecting it immediately into the active Chat Session context. |

---

### Phase 6: Plan/Act Mode & The Autonomous Loop (System A - 3090) 💡

**Objective:** Implement the "Plan/Act" workflow. The Primary LLM (Strategist) defines the work, and an asymmetric "Observer/Artificer" agent loop executes it using the tools built in Phase 5.

**Hardware Strategy (NVIDIA 3090 - 24GB VRAM):**
* **Plan Mode:** Qwen 14B (Strategist).
* **Act Mode:** Qwen 14B (Observer/Reasoning) + Qwen 7B Coder (Artificer).

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **6.1** | **Implement `ModeSwitcher` Service** | `SovereignWorkshop.Chat` / `ModeSwitcher.cs` | Create a service to command the LLM host to: <br> 1. **Unload:** Unload the current Strategist model. <br> 2. **Load Asymmetric Pair:** Load the Observer (14B) and Artificer (7B) simultaneously. |
| **6.2** | **Refactor `ChatRequestHandler` for Handoff** | `SovereignWorkshop.Chat` | **The Handoff Protocol:** <br> When the user initiates "Act Mode": <br> 1. The **Strategist** is prompted to summarize the recent chat into a strict JSON `ExecutionBlueprint`. <br> 2. This blueprint is persisted to the session. <br> 3. The `ModeSwitcher` unloads the Strategist and initializes the Act Mode loop. |
| **6.3** | **The Observer (Role 1: The Architect)** | `SovereignWorkshop.Chat` / `ObserverHandler.cs` | **Model:** 14B Reasoning Model. <br> 1. **Input:** Receives the `ExecutionBlueprint`. <br> 2. **Action:** Decomposes the high-level blueprint into a series of atomic `TechnicalStep` objects (e.g., "Use `search_files_by_name` to find Service.cs"). <br> 3. **Output:** A `TechnicalPlan`. |
| **6.4** | **The Artificer (The Builder)** | `SovereignWorkshop.Chat` / `ArtificerHandler.cs` | **Model:** 7B Coder Model. <br> 1. **Input:** Receives a single `TechnicalStep` from the plan. <br> 2. **Action:** Executes the task using **Phase 5 Tools** (Emissary/MCP). <br> 3. **Constraint:** It does not "plan"; it only executes the strict instruction given by the Observer. |
| **6.5** | **The Observer (Role 2: The Inspector)** | `SovereignWorkshop.Chat` / `ObserverHandler.cs` | **Model:** 14B Reasoning Model. <br> 1. **Input:** The output/diff generated by The Artificer. <br> 2. **Action:** Verifies the code against the original `TechnicalStep`. <br> 3. **Decision:** <br> * **Pass:** Marks step complete, triggers next step. <br> * **Fail:** Generates a `CorrectionInstruction` and sends it back to The Artificer. |

---
