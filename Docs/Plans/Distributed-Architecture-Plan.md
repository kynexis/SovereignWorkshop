# Implementation Plan: Sovereign Workshop "Refined Vision"

### Executive Summary

This plan outlines the refactoring and extension of the existing `SovereignWorkshop` application to realize the "Refined Vision" architecture. The primary objectives are to:

1.  **Introduce 'The Librarian'**: A new, dedicated intelligent agent for asynchronous, long-term knowledge stewardship.
2.  **Formalize Weaver-Librarian Orchestration**: Separate high-priority (real-time retrieval) from low-priority (background archival) tasks.
3.  **Implement the 'Genesis Document' Structure**: Enforce the hierarchical knowledge schema within The Librarian's logic.
4.  **Transition to a Distributed Architecture**: Physically separate the "Hot" real-time system (3090+3080) from the "Steward" archival system (1080TI).
5.  **Implement "Artificer/Observer" Mode**: Create a specialized, dual-agent mode for advanced coding tasks.

---

### Core Architectural & Hardware

1.  **System A (Primary / "Hot") - NVIDIA 3090 + 3080:**
    *   This system runs `SovereignWorkshop.Server` and `SovereignMCPServer`.
    *   **Primary Agent Roles (Chat/Observer/Artificer):** (3090) Runs a single, large LLM instance: **`GPT-OSS-20B_Q6_K`**. This instance is configured with **3 parallel processing slots**, each with a **130k context window**, allowing it to handle multiple, concurrent reasoning tasks.
    *   **Illuminator Role when needed (Mode 3):** (3080) Runs **`Qwen3-VL-8B_Q5_K_M`** with 2 parallel slots (~40k context each). This single Vision-Language (VL) model is used for:
    *   **The Illuminator:** Local image processing and description generation. Images are hosted directly on the server for processing.
    *   **Mode 1 (Strategy/Chat):** (3090) Uses one or more slots of the `GPT-OSS-20B` model for user interaction and high-level strategy.
    *   **Mode 2 (Implementation):** (3090) The `GPT-OSS-20B` model uses its parallel slots to run **The Artificer** and **The Observer** agents concurrently.

2.  **System B (Secondary / "Steward") - NVIDIA 1080TI :**
    *   This system runs the `SovereignWorkshop.Librarian` and `SovereignWorkshop.Weaver.Api` service.
    *   It manages all long-term memory and archival processes.
    *   It hosts two key models running concurrently:
    **The Weaver:** `Qwen3-VL-4B` Real-time summarization + Long-term memory generation. Creates 'Books' for archival and general summaries for sessions. (Dual layered collections based on if they are 'warm' or 'cold'.) Slot size is **~45k tokens** SlotId = 0.
    **The Synthesizer:** `Qwen3-VL-4B` Real-time context synthesis (retrieval from RAG and real-time conversation logs.) for injection to other LLMs. Slot size is **~45k tokens** SlotId = 1.
    **The Synthesizer:** `Qwen3-VL-4B` Optionally synthesizes Attachment Descriptions from the Illuminator if enabled that is combined with context synthesis.
    * 
    * The Librarian operates on the relational database and runs via queued background services. It can operate after the weaver has finished processing a volume on the same slot.
    **Librarian Model:** `Qwen3-VL-4B` is used for context comparison and archival decisions. It manages the persistent data stores (`LibrarianDbContext` for metadata and `ChromaDB` for vectors). **~45k tokens**slotId = 0.
    * **Embedding Model:** **`Qwen3-Embedding-0.6B-f16`** generates vectors for all incoming text. (Offloaded to CPU + RAM)
    
   [Deprecated]
   * **Reranker Model:** **`Qwen3-Reranker-0.6B-Q8_0`** is used to refine search results for higher retrieval accuracy.
    It manages the persistent data stores (`LibrarianDbContext` for metadata and `ChromaDB` for vectors).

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

**Objective:** Build the intelligent archival service, starting with the foundational data flow and the "Layer 1" rule-based filter and Layer 2 LLM reasoning.

**Hardware Strategy:**
*   **The Librarian:** `Qwen3-VL-4B` on System B (1080TI).
*   **Embedding & Reranking:** `Qwen3-Embedding-0.6B-f16` and `Qwen3-Reranker-0.6B-Q8_0` run alongside the Librarian on System B.

| Task ID | Task Description                                           | Key Components | Acceptance Criteria                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| :--- |:-----------------------------------------------------------| :--- |:--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **1.1** | **High-Priority: Retrieval Endpoint**                      | `POST /api/v1/retrieve` | Implement the retrieval endpoint with a reranking step. <br> 1. Receives a query string. <br> 2. Generates an embedding for the query. <br> 3. Queries `ChromaDB` for a broad set of *semantically similar chunks* (e.g., top 20). <br> 4. **Uses the Reranker model** to re-sort the results for contextual relevance. <br> 5. Uses metadata from the top reranked chunks to retrieve the **full, canonical context** from the `LibrarianDbContext`. <br> 6. Returns this structured, high-fidelity context to the `ContextSynthesizer`.                                                                                                                                                                                     |
| **1.2** | **Low-Priority: Intake Endpoint**                          | `POST /api/v1/intake` | Implement the intake endpoint. It must be asynchronous. <br> 1. Receives the **full text** of the "summary candidate" from the Weaver. <br> 2. **Stores this full text** and its metadata (e.g., links to 'Book' or 'Part') in the `LibrarianDbContext`. This establishes the canonical record *first*. <br> 3. Enqueues the `ID` of this new relational entry for background processing. <br> 4. Returns `202 Accepted` *immediately* to the Weaver.                                                                                                                                                                                                                                                         |
| **1.3** | **Background: "Layer 1" Archival & Rule-Based Assessment** | `LibrarianBackgroundService.cs` | Create a hosted background service to process the intake queue. For each new `ID`: <br> 1. **Retrieve & Chunk:** Get the full text from `LibrarianDbContext` and perform chunking. <br> 2. **Embed & Store:** Generate embeddings for each chunk (using `qwen3-embedding-0.6b`) and store them in `ChromaDB`, linking them back to the `LibrarianDbContext` `ID`. <br> 3. **"First-Pass" Assessment:** Perform a **code-based, rule-based logic** check (e.g., "get top 10 results; if any score > 0.75, reject"). This is the "Layer 1" filter, *not* an LLM. <br> 4. **Final Decision:** Based *only* on this rule-based assessment, formally "archive" (make searchable) or "reject" the entry. |
| **1.4** | **Genesis Document Data Model**                            | `LibrarianDbContext.cs` | Implement the `Book`, `Part`, `Section`, `Artifact`, `Revelation` classes and the `DbContext` (using EF Core). <br> > This structured, relational data is the **critical foundation** for the *future* 'Layer 2' LLM, as it provides the hierarchy the LLM will eventually reason over.                                                                                                                                                                                                                                                                                                                                                                                                                       |
| **1.5** | **Implement 'Layer 2' - LLM Reasoning Service**            | `LibrarianDecisionService.cs` | **This is the *next* logical step *after* Phase 1.4 is complete.** <br> 1. Integrate the `Qwen3-VL-4B` 'Librarian Model' into a new service. <br> 2. Modify the Phase 1.3 flow: Candidates that *pass* the "Layer 1" rule-based filter are now sent to this service. <br> 3. The LLM will perform **nuanced, contextual reasoning** (e.g., "Is this a new perspective on an existing 'Artifact'?" or "Is this redundant given its 'Doctrine'?"). <br> 4. The LLM will provide **generative justifications** for its final "Accept" or "Reject" decisions.                                                                                                                                               |

#### Notes on Vector Logic (For Phase 1 Refinement)
- When the Librarian determines a "Merge" or "Append" is necessary, it acts on the Relational DB first (Source of Truth). It then re-chunks the modified book, deletes old vectors, and upserts new vectors to Chroma.

---

### Phase 2: Refactoring The Weaver & Migration Architecture (System A - 3090) 🕸️ - COMPLETED

**Objective:** Modify the existing architecture to offload memory functions to The Librarian. This phase also handles the critical migration of 2M+ tokens of history using a dedicated batching mechanism.

**Key Hardware Constraint:** The Weaver (`Qwen3-VL-8B`) has a working context of **~40k tokens**.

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
| **3.5** | **Infrastructure: Deploy `llama-server`** | **System A (3090+3080) & System B (1080TI)** | Replace Ollama services with `llama-server` instances. <br> **Crucial Configuration:** <br> * **System A (3090):** `GPT-OSS-20B` with `-np 3` for **3 parallel 130k slots**. <br> * **System A (3080):** `Qwen3-VL-8B` with `-np 2` for **2 parallel ~40k slots**. <br> * **System B (1080TI):** Load `Librarian`, `Embedding`, and `Reranker` models. <br> * **All Instances:** Use `--cont-batching` (or `-cb`) and `--n-gpu-layers 99`. |

---

### Phase 3.6: Intermission & Clean Up 🧹 - COMPLETED

**Objective:** Stabilize the transition from legacy workshop to the distributed client-server architecture.

- **System A:** `SovereignWorkshop.Server` (Orchestrator) + `SovereignWorkshop.Chat` (LLM Host) + `SovereignWorkshop.Weaver` (Migration Batcher).
- **System B:** `SovereignWorkshop.Librarian` (Intake + Retrieval) + `LlamaServerEmbeddingProvider` (Embedding Provider).
- **Tasks:**
    - Verification of System A <-> System B communication.
    - Client-side integration.
    - Main Logic Flow Verification
    - Architecture Improvements
    - Code Cleanup and Documentation updates.
    - Full Migration of history.
---

### Phase 4: Local Multi-Modal & Attachment Pipeline (System A - 3080) 🖼️ - COMPLETED

**Objective:** Overhaul the attachment system to support efficient local processing on the "Hot" system. Instead of passing heavy Base64 strings, a dedicated Vision-Language (VL) model converts visual data into descriptive text. This text is then synthesized with RAG data.

**Hardware Strategy:**
*   **The Illuminator:** The `Qwen3-VL-8B_Q5_K_M` model running on **System A (3080)**.

| Task ID | Task Description                        | Key Components                                | Acceptance Criteria                                                                                                                                                                                                                             |
| :--- |:----------------------------------------|:----------------------------------------------|:------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **4.1** | **Refactor Storage & Hosting**          | `AttachmentProcessor` / `FileController`      | 1. Stop passing Base64 strings in the internal context object. <br> 2. Save uploaded files to a local `wwwroot/uploads` directory, making them accessible via a URL. <br> 3. Host images directly on the server for the local Illuminator model to access. |
| **4.2** | **Implement "The Illuminator" Service** | `SovereignWorkshop.Illuminator` (New Project) | Create a dedicated service wrapping the VL Model on System A. <br> **Input:** File Path/URL. <br> **Output:** Detailed textual description of the image/document.                                                                                           |
| **4.3** | **Integrate Description Pipeline**      | `AttachmentProcessor`                         | Modify the flow: <br> 1. User uploads file. <br> 2. Processor saves file and makes it available via a local URL. <br> 3. Processor *immediately* calls "The Illuminator". <br> 4. The generated description is stored as the `Content` of the attachment in the database. |
| **4.4** | **Synthesize Description + RAG**        | `ContextSynthesizer`                          | Update the Synthesizer to ingest the *Attachment Description* alongside RAG chunks. <br> **Result:** The Primary LLM receives a prompt containing: "Context from Database: [X]... Context from Attachments: [Image 1 depicts a UML diagram...]" |

---

### Phase 5 (Revised): The Tool-Enabled Agentic Loop - COMPLETED

# **Notes on Completion of Phase 5:** Microsoft Agent Framework was not used in this phase. No library was used and instead our own LLM pipeline was modified to support tool calling.

**Objective:** Fully integrate external tooling capabilities for web and IDE interaction by establishing a robust, distributed tool-calling architecture. This phase transitions the system from a simple chat model to a true agentic framework, using `agent-framework` as the foundation for future "Plan/Act" cycles.

---

### Phase 5.A: Web Tooling Integration (The World-Aware Agent) - COMPLETED

**Objective:** Grant the agent the ability to search the web for up-to-date information and browse specific URLs to gather context, using the `SovereignMCPServer` as the execution engine.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.1** | **Define Core Web Tool Contracts** | `SovereignWorkshop.Core` | In the shared library, define interfaces for the new capabilities: <br> `public interface IWebSearchTool { Task<string> ExecuteAsync(string query); }` <br> `public interface IWebBrowseTool { Task<string> ExecuteAsync(string url); }` |
| **5.2** | **Implement Web Tools in MCPServer** | `SovereignMCPServer` | Create new classes in a `Tools/Web` folder: <br> 1. **`GoogleWebSearchTool.cs`**: Implements `IWebSearchTool`. Uses `HttpClient` to call a search API (e.g., Google Custom Search, SerpApi) and formats the results (links, snippets) into a clean string. <br> 2. **`ContentBrowseTool.cs`**: Implements `IWebBrowseTool`. Uses `HttpClient` with a library like `HtmlAgilityPack` to fetch and parse the main textual content from a URL, stripping HTML tags. |
| **5.3** | **Expose Web Tools via MCP API** | `SovereignMCPServer` | Create a new `WebToolsController.cs`. <br> 1. Expose `POST /mcp/tools/web_search` which takes a query and invokes `IWebSearchTool`. <br> 2. Expose `POST /mcp/tools/web_browse` which takes a URL and invokes `IWebBrowseTool`. <br> These endpoints are for server-to-server communication only. |

---

### Phase 5.B: IDE Integration & Contextual Tools (The Code-Aware Agent) - COMPLETED

**Objective:** Enable the agent to interact directly with the developer's IDE to read and understand the project structure and file contents.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.4** | **Define Core IDE Tool Contracts** | `SovereignWorkshop.Core` | Define interfaces for file interactions: <br> `public interface IReadFileTool { Task<string> ExecuteAsync(string path); }` <br> `public interface ISearchFilesTool { Task<List<string>> ExecuteAsync(string pattern); }` |
| **5.5** | **Implement IDE Tool Proxies in MCPServer** | `SovereignMCPServer` | Create `IdeToolsController.cs`: <br> 1. Expose `POST /mcp/tools/read_file`. This endpoint does not contain the logic itself; it validates the request and forwards it to the connected `SovereignEmissary` plugin. <br> 2. Expose `POST /mcp/tools/search_files`. This endpoint likewise forwards the file search pattern to the plugin. |
| **5.6** | **Implement Emissary Backend Bridge** | `SovereignEmissary` (Kotlin) | 1. Establish a persistent connection (WebSocket recommended) from the Rider plugin to the `SovereignMCPServer`. <br> 2. Implement message handlers in the plugin to listen for `read_file` and `search_files` commands. <br> 3. Use the IntelliJ Platform SDK (`VfsUtil`, `FilenameIndex`) to perform the requested file operations. <br> 4. Send the results back to `SovereignMCPServer` over the connection. |
| **5.7** | **Implement Manual Context Injection** | `SovereignEmissary`, `SovereignWorkshop.Server` | 1. In Rider, create a right-click editor action ("Push to Workshop"). <br> 2. When triggered, this action will make a direct HTTP call to a new endpoint on `SovereignWorkshop.Server` (e.g., `POST /api/v1/chat/inject-context`). <br> 3. The main server then adds the provided code snippet to the current chat session's context. |

---

### Phase 5.C: Agent-Framework Foundation (The Agentic Loop) - COMPLETED

**Objective:** Replace the direct LLM call pipeline with the `agent-framework` to provide a formal structure for agentic loops, tool definitions, and tool execution.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.8** | **Create Agent-Framework Adapter** | `SovereignWorkshop.Adapters` | Create `AgentFrameworkAdapter.cs`. <br> 1. This class will implement `Microsoft.AgentFramework.IChatClient`. <br> 2. Its constructor will take your existing `ILlmClient` abstraction as a dependency. <br> 3. It will translate `agent-framework`'s request objects into the format your `ILlmClient` expects (for llama.cpp) and translate the responses back. This bridges your existing infrastructure to the new framework. |
| | <details><summary><b>Developer Note: Qwen3 Chat Template for Tool Calling</b></summary>The core responsibility of the `AgentFrameworkAdapter` is to strictly adhere to the native Qwen3 chat template for tool interactions. This is non-negotiable for reliable performance.<br><br>**Prompt Generation:**<br><ul><li>The adapter must format the system prompt to include the `<tools>` XML block.</li><li>Inside this block, each tool provided by the `ToolRegistryService` must be serialized into its JSON representation.</li></ul>**Response Parsing:**<br><ul><li>The adapter must parse the LLM's output to detect and extract the JSON payload from within the `<tool_call>...</tool_call>` XML tags.</li><li>This extracted payload will then be used to invoke the correct tool via the central handler.</li></ul>**Result Injection:**<br><ul><li>After a tool is executed, the adapter must format the result into a `<tool_response>...</tool_response>` block and place it inside a new `user` message for the next turn in the conversation.</li></ul>This ensures the agent leverages the model's fine-tuning for function calling, rather than relying on generic prompting. </details> | | |
| **5.9** | **Implement Central Tool Registry** | `SovereignWorkshop.Server` | Create a `ToolRegistryService.cs`. <br> 1. This service will be responsible for defining all available tools to the agent (`web_search`, `read_file`, etc.). <br> 2. For each tool, it will store its name, a JSON schema description (for the Qwen template), and the `MCPServer` endpoint URL (`http://localhost:5150/mcp/tools/web_search`). |
| **5.10** | **Refactor Chat Handler to Use Agent** | `SovereignWorkshop.Server` / `ChatRequestHandler.cs` | 1. **Remove direct `ILlmClient` calls.** <br> 2. Inject the `ToolRegistryService` and the `AgentFrameworkAdapter`. <br> 3. Create a `Microsoft.AgentFramework.Agent` instance. <br> 4. **Register Tools:** Get the tool definitions from the registry and provide them to the agent. <br> 5. **Define Tool Invocation:** The agent's tool invocation logic will use the `ToolRegistryService` to find the correct endpoint for a given tool name and use a typed `HttpClient` to call the `SovereignMCPServer`. |
| **5.11** | **Initiate the Agentic Loop** | `SovereignWorkshop.Server` / `ChatRequestHandler.cs` | 1. Instead of a single call, the main processing logic will now be `await agent.InvokeAsync(messages)`. <br> 2. The `agent-framework` will now automatically handle the entire loop: sending the prompt with tool definitions, parsing the LLM response, invoking your tool logic via the handler from 5.10, and looping until a final text answer is generated. <br> 3. The final response is then streamed back to the UI. |

---

### Phase 6 (Final): Advanced Session Context & Memory - COMPLETED

**Objective:** Implement a sophisticated session management system capable of linking multiple, prioritized knowledge collections. Simultaneously, introduce a dedicated short-term memory pipeline that summarizes active conversations and archives them in the Librarian for immediate retrieval.

---

### Phase 6.A: Multi-Collection Linking & Prioritization - COMPLETED

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **6.1** | **Establish Many-to-Many Link** | `SovereignWorkshop.Server` / `Data/Entities/` | In the **server's** `ApplicationDbContext`, create the `SessionCollectionLink` join entity (`{ SessionId, CollectionId, IsWarm }`). Generate and apply the migration. |
| **6.2** | **Create Link Management API** | `SovereignWorkshop.Server` / `Controllers/` | Implement endpoints to allow the client to associate multiple `CollectionId`s with a `SessionId` and set their `IsWarm` status. |
| **6.3** | **Enhance `ContextSynthesizer`** | `SovereignWorkshop.Weaver` / `Services/ContextSynthesizer.cs` | Refactor the Synthesizer to read the `SessionCollectionLink`s and construct a prioritized list of collection names to search (e.g., `[ "session_{id}", "warm-1", "cold-2" ]`), passing this list to the Librarian. |
| **6.4** | **Update Librarian Retrieval Endpoint** | `SovereignWorkshop.Librarian` / `LibrarianController.cs` | Modify the `POST /api/v1/retrieve` endpoint to accept a `List<string> collectionNames` in its request body and query ChromaDB across all specified collections. |

---

### Phase 6.B: Short-Term Memory Archival & Retrieval - COMPLETED

**Objective:** Implement the end-to-end pipeline for creating, chunking, and storing conversational summaries as a first-class, searchable memory type within the Librarian.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **6.5** | **Create `SessionSummary` Entity** | `SovereignWorkshop.Librarian` / `Data/Entities/` | In the **Librarian project**, create the `SessionSummary` entity (`{ Id, SessionId, Content, CreatedUtc }`) and update the `LibrarianDbContext`. This table holds the canonical summary text. |
| **6.6** | **Implement Summary Intake Endpoint** | `SovereignWorkshop.Librarian` / `LibrarianController.cs` | Create the new endpoint. <br> **Route:** `[HttpPost("intake/session-summary")]` <br> **Logic:** <br> 1. Receives a `SessionId` and `Content`. <br> 2. Creates and saves a new `SessionSummary` entity. <br> 3. Immediately calls the new helper method from `LibrarianIntakeHelpers` to process this summary. |
| **6.7** | **Implement Summary Chunking Helper** | `SovereignWorkshop.Librarian` / `Utils/LibrarianIntakeHelpers.cs` | Create a new method `ProcessSessionSummaryAsync(SessionSummary summary)`. <br> **Logic:** <br> 1. Applies a **recursive character text splitter** to `summary.Content`. <br> 2. For each chunk, generates an embedding. <br> 3. Stores the chunk vectors in ChromaDB under the collection name `session_{summary.SessionId}`. |
| **6.8** | **Create `SessionSummarizer` Service** | `SovereignWorkshop.Weaver` / `Services/` & `Interfaces/` | 1. Create a new `ISessionSummarizer` interface. <br> 2. Create the `SessionSummarizer` class. This class will be an adaptation of `WeaverSummarizer`. <br> 3. The core logic will be the same (formatting a transcript and calling the LLM), but it will use a **new system prompt** designed for open-ended conversational summarization. |
| **6.9** | **Integrate Server-Side Logic via Bridge** | `SovereignWorkshop.Server` / `Services/ChatRequestHandler.cs`, `Controllers/LibrarianBridgeController.cs` | 1. In `ChatRequestHandler`, inject `ISessionSummarizer`. <br> 2. When the summarization trigger is met, call the `SessionSummarizer` to generate the summary string. <br> 3. The `ChatRequestHandler` will then call a method on the `LibrarianBridgeController`, which in turn makes the final `HttpClient` call to the Librarian's `POST /api/v1/intake/session-summary` endpoint. |
| **6.10** | **Finalize Retrieval Hierarchy** | `SovereignWorkshop.Weaver` / `Services/ContextSynthesizer.cs` | Ensure the logic from task **6.3** is complete. When constructing the prioritized list of collections, the `ContextSynthesizer` must **always** place the `session_{sessionId}` collection name at the very beginning of the list, making it the highest priority for every retrieval operation. |

---

### Phase 6.11: Intermission & Clean Up 🧹 - (In Progress)

**Objective:** Finalize the implementation of the advanced session context and memory features as well as the illuminator, and clean up the codebase.

- **Verification Status:** - Complete
    - Verification of Illuminator + Attachment Processor Integration on **System A**. - DONE
    - Verification of Web Tool Integration - DONE
    - Verification of IDE Tool Integration - DONE

- **General Improvements:** - ONGOING
    - Architecture Refinement
    - Code Cleanup and Documentation updates.

- **Client-Side Improvements:** - NOT STARTED
    - Multiple Collections to Session link UI Update.
    - Session Summary Archival and Retrieval UI Integration.

---

### Phase 7: Plan/Act Mode & The Autonomous Loop (System A - 3090+3080) 💡 (In Progress)

**Objective:** Implement the "Plan/Act" workflow. The Primary LLM (Strategist) defines the work, and an asymmetric "Observer/Artificer" agent loop executes it using the tools built in Phase 5.

**Hardware Strategy (NVIDIA 3090+3080):**
*   **Core Models:** Qwen3-30B-A3B-VL or Qwen3-14B + Qwen3-4B-VL (3090+3080)
*   **Plan Mode:** A primary agent (Strategist/Architect) uses either Mode 1 or Mode 3. (Qwen3-30B-A3B-VL or Qwen3-14B + 4B-VL Illuminator). Both modes provide multi-modal options. 1 slot ~100k context for both. 50k on illuminator.

*   **Core Model:** A single `GPT-OSS-20B_Q6_K` (Mode 2) instance manages all agentic roles. 4 slots or more with 131k context each.
*   **Act Mode:** The Observer and Artificer agents run concurrently, each utilizing one of the parallel 130k context slots. This replaces the previous model-swapping approach with a more efficient parallel processing workflow.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **7.1** | **Implement `ModeSwitcher` Service** | `SovereignWorkshop.Chat` / `ModeSwitcher.cs` | Create a service that manages the state transition from "Plan" to "Act". Instead of loading/unloading models, it will be responsible for preparing and delegating tasks to the appropriate agent handlers (Observer/Artificer) that leverage the parallel slots of the `GPT-OSS-20B` model. |
| **7.2** | **Refactor `ChatRequestHandler` for Handoff** | `SovereignWorkshop.Chat` | **The Handoff Protocol:** <br> When the user initiates "Act Mode": <br> 1. The **Strategist** (`GPT-OSS-20B`) is prompted to summarize the recent chat into a strict JSON `ExecutionBlueprint`. <br> 2. This blueprint is persisted to the session. <br> 3. The `ModeSwitcher` initializes the Act Mode loop, passing the blueprint to the Observer. |
| **7.3** | **The Observer (Role 1: The Architect)** | `SovereignWorkshop.Chat` / `ObserverHandler.cs` | **Model:** `GPT-OSS-20B`. <br> 1. **Input:** Receives the `ExecutionBlueprint`. <br> 2. **Action:** Decomposes the high-level blueprint into a series of atomic `TechnicalStep` objects (e.g., "Use `search_files_by_name` to find Service.cs"). <br> 3. **Output:** A `TechnicalPlan`. |
| **7.4** | **The Artificer (The Builder)** | `SovereignWorkshop.Chat` / `ArtificerHandler.cs` | **Model:** `GPT-OSS-20B`. <br> 1. **Input:** Receives a single `TechnicalStep` from the plan. <br> 2. **Action:** Executes the task using **Phase 5 Tools** (Emissary/MCP). <br> 3. **Constraint:** It does not "plan"; it only executes the strict instruction given by the Observer. |
| **7.5** | **The Observer (Role 2: The Inspector)** | `SovereignWorkshop.Chat` / `ObserverHandler.cs` | **Model:** `GPT-OSS-20B`. <br> 1. **Input:** The output/diff generated by The Artificer. <br> 2. **Action:** Verifies the code against the original `TechnicalStep`. <br> 3. **Decision:** <br> * **Pass:** Marks step complete, triggers next step. <br> * **Fail:** Generates a `CorrectionInstruction` and sends it back to The Artificer. |

---

### Updates to above architecture

**Major Code Changes**
* Microsoft.Extensions.AI + Semantic Kernel - Deprecated in favor of custom abstraction and vendor agnostic layer (LLMClient) with adapters.
* `ContextSynthesizer` - Deprecated to simplify RAG injection and make chat a responsive experience. 
* `LlamaServerAdapter` & `ChatRequestHandler` - Streaming overhaul using `IAsyncEnumerable` over SignalR.
* `SovereignWorkshop.Illuminator` - Deprecated in favor of Qwen3.5 models integrated vision capabilities. Attachment pipeline simplification.
* `ModeSwitcher` - Deprecated due to one model instance (Qwen3.6 27B) being used for all roles (Strategist/Weaver/

**Model Changes**
* Qwen3.6 27B - Strategist+Weaver & Observer+Artificer - Chat and context injection prioritized for speed. Three slots, ~100k context each.
* Qwen3.5 4B + 2B Reranker - Librarian

---

### TODOs based on Priority:

* Implement logic in code for 2B reranker on System B to improve retrieved chunk relevance.
* Refactor embedding and reranking on SystemB to use `TeiEmbeddingProvider` (Text Embeddings Inference) instead of `LlamaServerEmbeddingProvider`.
* Short Term memory collection + multi collection links:
    - When a session is deleted, also delete the related short term session collection that was created.
    - Update frontend UI to support displaying multi collections and unlinking.
    - Implement Heat based system (Reference `Heat-Based-Short-Term-Memory.md`)
    
---

### Future Improvement Ideas:

* Implement Heat based system (Reference `Heat-Based-Short-Term-Memory.md`)
* Phase 7 should include another collection layer for only technical codebase documentation.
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



Pending Optimizations

    *   **TEI Provider Transition:** Move vector ingestion tasks entirely to `TeiEmbeddingProvider` from the legacy `LlamaServerEmbeddingProvider` to speed up embedding and ingestion times.

    Multi-Collection Interface: Add a UI component to link, weight, or detach collections (such as knowledge bases or memory books) on a per-session basis.

    Vector Heat-Based Management: Integrate heat decay algorithms to prioritize fresh short-term memories while gradually shifting older records into cold archival status.
