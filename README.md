# Sovereign Workshop

Sovereign Workshop is a full-stack, AI-powered chat application designed for robust, real-time conversations. It features a highly configurable and observable Retrieval Augmented Generation (RAG) system with flexible support for cloud-based (Google Gemini, Vertex AI) and local (OpenAI-compatible and kernel-backed) Large Language Models (LLMs).

The project uses a .NET (C#) backend with SignalR and a React (TypeScript) frontend, built for stability, extensibility, and autonomy. Key capabilities include persistent session storage, file attachments, and explicit separation between conversational and system-level messages.

## Key Technologies

*   **Backend:** .NET 8, ASP.NET Core, SignalR, Entity Framework Core
*   **AI Orchestration:** Custom built adapters (for LLM abstraction, plugins, and memory) *Dropped Semantic Kernel/Microsoft Extensions AI
*   **Resilience:** Polly (v7) for transient fault handling and API call protection
*   **Frontend:** React, TypeScript, Vite, Zustand, SignalR Client
*   **Database:** SQLite (default, easily configurable)
*   **AI Models / Providers:** Primary llama.cpp with Qwen Models. Google Gemini, Vertex AI, OpenAI-compatible local LLMs (e.g., Ollama/KoboldCpp), and kernel-backed local models
*   **Adapters:** VertexClientAdapter, GeminiClientAdapter, KernelClientAdapter, LlamaServerAdapter, OllamaAdapter (used for both local kernel-backed flows and OpenAI-compatible endpoints)
*   **Embedding Generators:** Provider-specific generators (e.g., OpenAiEmbeddingGenerator, KernelEmbeddingGenerator, VertexEmbeddingGenerator, GeminiEmbeddingGenerator)
*   **Vector Database:** ChromaDB

## Core Features

*   **Flexible LLM Backend:** Dynamically switch between Gemini, Vertex AI, kernel-backed generators, and local OpenAI-compatible LLMs via configuration and DI. This enables cost-effective and private AI interactions.
*   **Vendor-Agnostic Architecture:** Core services (summarization, token counting, embeddings) are built against generic interfaces (`ISummarizer`, `ITokenCountingClient`, `IEmbeddingProvider`), making it easy to swap LLM providers or embedding backends.
*   **Robust API Resilience:** Cloud-based LLM calls are protected by advanced Polly policies (Retry, Timeout, Circuit Breaker) to ensure stability and prevent runaway API usage.
*   **Real-time Chat:** Instant message delivery and UI updates via SignalR. Requests and server broadcasts are SignalR-driven (the chat flow no longer relies on a REST POST request for core message delivery).
*   **Intelligent RAG with Linked Collections:** Sessions can be linked to reusable RAG collections (Codexes). The Codex collection remains the primary RAG store for retrieval and embedding management.
*   **Automated Conversation Memory:** A `ContextWeaver` service manages conversation length, archives older parts of a conversation, and persists condensed summaries back into the vector store to maintain a long-term retrievable memory.
*   **Context Synthesis Separation:** A new `ContextSynthesizer` service synthesizes user prompts together with retrieved chunks from the database and produces injected context. This separates synthesis/injection logic from the memory/archival responsibilities of the `ContextWeaver`.
*   **Decoupled & Simplified Logic:**
    *   **Unified Message Model:** A single `ServerMessage` DTO on the backend and `ClientRequestModel` on the frontend streamline message handling.
    *   **Centralized Mappers:** A static `MessageMapper` class maps transport DTOs to domain types and provides role normalization (see `ToLlmRole`).
    *   **Dedicated Attachment Service:** `AttachmentProcessor` cleanly separates attachment handling from request handling.
*   **Expanded Role Handling & Persistence:** Several new semantic roles were introduced (e.g., `Developer`, `Error`, `Notification`, `Diagnostics`) and the mapping logic (see `MessageMapper.ToLlmRole`) normalizes them for the LLM. Except for `notification` and `diagnostics`, all roles are persisted to the database to preserve provenance and role-specific handling.
*   **Per-Adapter Embedding Generators:** Each adapter has an associated embedding generator (for example, `KernelEmbeddingGenerator` and `OpenAiEmbeddingGenerator`). This allows each provider/adapter to control embedding specifics while using the common `IEmbeddingProvider` interface.
*   **Enhanced Diagnostics & Monitoring:** Diagnostic endpoints and logs provide visibility into RAG operations (retrieved chunks, synthesized context) and adapter health.
*   **Session Persistence:** Chat history, model settings, and user preferences (like selected Ghost Identity) are saved to the database.

## Getting Started

### Prerequisites

*   **.NET SDK 8.0** or later
*   **Node.js 20** or later
*   **ChromaDB:** A running instance of ChromaDB (e.g., via Docker).
*   **LLM Backend:** One or more of:
    - **Google Gemini API Key** (for cloud-based AI)
    - **Vertex AI** credentials/configuration
    - **Local OpenAI-compatible LLM server** (e.g., Llama Server, Ollama, KoboldCpp)
    - **Kernel-backed local models** (via configured kernel adapters)

### 1. Configure the Backend

1.  Navigate to the server directory:
    ```bash
    cd SovereignWorkshopServer
    ```
2.  Create or update `appsettings.json` (or `appsettings.Development.json`) to configure your LLM provider(s). The active provider(s) and adapter resolution are controlled by DI and `LLMSettings`.

    There are multiple supported patterns (Gemini, Vertex, Local, Kernel). See example provider configuration snippets in the server project for the most current keys. Note: Model settings on the server were revamped — refer to `ModelSettings.cs` for the current allowed fields and the shape of prompt/tool/provider overrides.

3.  Configure your database connection string and ChromaDB endpoint in `appsettings.json`:
    ```json
    {
      "ConnectionStrings": {
        "DefaultConnection": "Data Source=SovereignWorkshop.db"
      },
      "Chroma": {
        "Endpoint": "http://localhost:8000"
      }
    }
    ```

### 2. Run the Backend

1.  From the `SovereignWorkshopServer` directory, restore dependencies and run the application:
    ```bash
    dotnet run
    ```
2.  The server will start and typically expose SignalR hubs and diagnostics endpoints. Database migrations are applied on startup if configured.

### 3. Run the Frontend

1.  In a new terminal, navigate to the client directory:
    ```bash
    cd SovereignWorkshopClient
    ```
2.  Install dependencies:
    ```bash
    npm install
    ```
3.  Start the development server:
    ```bash
    npm run dev
    ```
4.  Open your browser to the Vite URL (often `http://localhost:5173`). The client connects to the backend using SignalR for real-time messaging.

## Architecture & Request Flow (Updated)

This section documents the runtime flow after recent refactors. Key changes: the chat flow is SignalR-first (no REST POST for core message delivery), and ChatController (REST-based) has been replaced by a SignalR-driven ChatRequestHandler. If any REST-only endpoints remain for message delivery, they are deprecated for core real-time flows and should be migrated or removed.

High-level runtime flow
1. Client → Server (SignalR)
    - The frontend builds a ClientRequestDto and sends it over SignalR to the server hub. The payload can include:
        - contents[] (message parts)
        - semanticRole, ghostIdentity, clientMessageId, sessionId, etc.
        - modelSettings (optional): grouped, provider-agnostic settings (PromptSettings, ToolSettings, ProviderOverrides)
    - Because SignalR is used, the traffic is real-time and connection-aware (broadcasts and presence can be leveraged).


2. ChatRequestHandler (SignalR-driven)
    - Receives ClientRequestDto via SignalR hub invocation.
    - Resolves or creates the session.
    - Calls AttachmentProcessor to persist attachments and replace inline data with attachment metadata.
    - Builds a ServerMessage (persisted domain message) from processed content and appends it to the session history.
    - If RAG is applicable, queries the Codex service to retrieve relevant chunks and sends them to ContextSynthesizer to produce injected context.
    - Delegates canonical LLM payload construction to LLMRequestBuilder and then to the selected adapter (ILLMClient) for provider-specific handling.


3. Canonical LLMRequest construction (LLMRequestBuilder)
    - Constructs a canonical LLMRequest containing:
        - ModelSettings (grouped/persistent settings used by adapters; see `ModelSettings.cs`)
        - History: system message (if present) -> injected context (from ContextSynthesizer) -> session messages (persisted, filtered for IsForModel)
    - The persisted ServerMessage history is the canonical source for conversation ordering to avoid duplicates.


4. Adapter layer (ILLMClient implementations)
    - Each adapter receives an LLMRequest and is responsible for:
        - Mapping ModelSettings → provider-specific generation fields (temperature, top_p, max_tokens, stop sequences, streaming, tooling flags).
        - Mapping LLMMessage.Role → provider role enum/string (preserve "system" explicitly).
        - Serializing and sending the provider request and converting the provider response into LLMResponse / ServerMessage.
    - Current adapters include:
        - GeminiClientAdapter (Google Gemini)
        - VertexClientAdapter (Vertex AI)
        - KernelClientAdapter (kernel-backed local or OpenAI-compatible endpoints via Semantic Kernel)
    - Each adapter typically has a corresponding embedding generator class (e.g., `OpenAiEmbeddingGenerator`, `KernelEmbeddingGenerator`, `VertexEmbeddingGenerator`, `GeminiEmbeddingGenerator`) implementing the `IEmbeddingProvider` interface.


5. Persist & Broadcast assistant reply
    - Adapter responses are transformed into ServerMessage assistant DTOs and:
        - Persisted (append to session)
        - Broadcast via SignalR to connected clients
        - Optionally returned or acknowledged over SignalR to the originating client

Important types & responsibilities
- ClientRequestDto (transport)
    - The client-to-server payload used over SignalR. Mirrors the TS `ClientModelSettings` / `ClientRequestModel` shapes.
- ModelSettings (server)
    - Grouped, provider-agnostic settings (PromptSettings, ToolSettings, ProviderOverrides). The server-side model has been revamped — check `ModelSettings.cs` for the current fields and the ContextSynthesis settings block.
- LLMRequest (runtime canonical)
    - History: ordered List<LLMMessage> (role + content)
    - ModelSettings: embedded (PromptSettings + ToolSettings + ProviderOverrides)
- ServerMessage (domain/persistence)
    - Persisted message entity stored in sessions and used to populate LLM history.
- MessageMapper
    - Central mapping helpers (including `ToLlmRole`) that normalize roles for the LLM and map transport DTOs to persisted ServerMessage objects.
- ContextWeaver & ContextSynthesizer
    - ContextWeaver: memory management, archival, and long-term summary embedding to Codex.
    - ContextSynthesizer: synthesizes and condenses retrieved chunks and prompt fragments into injected context used by the next LLM invocation.

Role handling notes
- Several new roles were added and are normalized in `MessageMapper.ToLlmRole`. Roles such as `Developer`, `Error`, `Notification`, and `Diagnostics` are recognized and mapped appropriately for LLM consumption.
- All roles are persisted to the database except for ephemeral-only roles (`notification` and `diagnostics`) which are typically not archived.

RAG / Codex flow
- If a session is linked to a Codex collection:
    - The Codex service is queried for relevant chunks (via similarity search).
    - The retrieved chunks are passed to ContextSynthesizer for condensation/synthesis.
    - Synthesized context is injected into the history prior to the user message, ensuring LLMRequestBuilder sees system/context before user content.
    - ContextWeaver remains responsible for memory trimming, archival, and embedding of synthesized summaries back to Codex.

## Architecture — SignalR Flow

![SignalR-driven request flow diagram](Docs/Assets/flow-diagram.svg)

### Distributed Architecture & Completed Phases (0–3)

The project has been extended into a two-service, distributed architecture with a formal implementation plan. Phases 0 through 3 of that plan have been completed, which introduces a separation between the real-time "Weaver" responsibilities and the long-term archival "Librarian" responsibilities.

High-level summary of the completed outcomes
- Phase 0 — Distributed Architecture & API Contract (COMPLETED)
    - A separate Librarian service and a service-to-service API contract were introduced.
    - The main server registers a typed HttpClient for Librarian communication.
    - Two core Librarian endpoints were defined for high-priority retrieval and low-priority intake.

- Phase 1 — The Librarian Service (COMPLETED)
    - The Librarian Web API implements:
        - POST /api/v1/retrieve — synchronous high-priority retrieval that returns canonical structured context.
        - POST /api/v1/intake — asynchronous intake that accepts full summary candidates, stores canonical records, and enqueues background processing.
    - A background archival pipeline (Layer 1) performs chunking, embedding, and rule-based assessment before an entry is marked searchable.
    - A relational "Genesis" data model (Book → Part → Section → Artifact → Revelation) is present to act as the canonical source for future LLM-based reasoning.

- Phase 2 — Weaver Extraction & Migration (COMPLETED)
    - Weaver logic (ContextWeaver, ContextSynthesizer, migration batcher) was extracted into a separate Weaver library with strict boundaries — no direct DB access.
    - The Weaver now sends summary candidates (Book-style objects) to the Librarian intake endpoint and calls the Librarian retrieval endpoint for synchronous retrievals.
    - A migration batching service was introduced to safely migrate large volumes of historical tokens into the Librarian using batched processing.

- Phase 3 — Solution Restructuring & Backend Migration (COMPLETED)
    - Core domain definitions were moved into a Core library (domain models, shared DTOs, interfaces).
    - Chat-related adapters and orchestration were reorganized into dedicated projects; Ollama-specific pieces were removed in favor of a standardized llama-server approach.
    - The server became a composition root that registers Weaver and Chat modules, and backend inference was migrated toward llama-server (with continuous-batching and parallel slot configuration).

What this means for developers and operators
- Function separation: Real-time LLM interactions (Weaver/Chat) now focus on low-latency behavior and delegate archival, embedding, and long-term knowledge management to the Librarian service.
- Clear contracts: Retrieval and intake flows are implemented as HTTP endpoints so the Weaver and other producers can integrate over the network.
- Migration path: Large historical archives can be batched, transformed into the canonical "Genesis" format, and safely ingested into the Librarian with background processing.
- Extensibility: The Genesis relational model and staged archival pipeline allow future improvements (Layer 2 LLM reasoning, reranking models, knowledge graphs) without reworking the core runtime chat flow.

Next visible milestones (upcoming / in-progress)
- Phase 1 refinements: Enhancing retrieval logic.
- Phase 3.5 (Current): Finalizing verification across System A (Hot/3090) and System B (Steward/3080), completing full history migration, and code cleanup.
- Phase 4: **Attachment Overhaul (Local Vision).** Replacing Base64 transfers with a dedicated Vision-Language (VL) pipeline. A specialized model will generate text descriptions for images/docs, which are then synthesized alongside RAG data for the Primary LLM.
- Phase 5: **IDE Integration & The Emissary.** Integrating `SovereignEmissary` (Kotlin Plugin) and `SovereignMCPServer` to give the Workshop direct "eyes and hands" inside the Rider IDE.
- Phase 6: **Plan/Act Mode.** Implementing the ModeSwitcher and the dual-agent Artificer/Observer loop to utilize Phase 5 tools for autonomous coding tasks.

For more detail on the distributed implementation plan, see Docs/Distributed-Architecture-Plan.md (or Distributed-Architecture-Plan.md at the repository root).

## Adapter README

This section provides a concise guide for implementing and registering new provider adapters and embedding generators. It replaces previous testing/operational/migration sections and is intended to live at the bottom of the main README. If you prefer, extract this to a separate ADAPTERS.md for more detailed multi-file instructions.

Overview
- Implement the ILLMClient interface for the provider you are adding. The adapter receives an LLMRequest and returns normalized LLMResponse / ServerMessage objects.
- Implement an IEmbeddingProvider-compatible generator when the provider offers embeddings (e.g., `VertexEmbeddingGenerator`, `OpenAiEmbeddingGenerator`, `KernelEmbeddingGenerator`, `GeminiEmbeddingGenerator`).
- Register services in DI (Program.cs) with clear precedence and failover logic — prefer kernel-backed generators where configured but allow OpenAI/Vertex/Gemini fallbacks.

Adapter implementation checklist
1. Map ModelSettings -> provider-specific fields
    - Use the server ModelSettings as the canonical source for prompt/tool/provider overrides.
    - Respect clamping/validation rules; consult AdapterMappingHelper for shared mapping logic.

2. Map roles & history
    - Preserve "system" role as the first entry.
    - Use the LLMRequest.History ordering (system -> context -> persisted messages).
    - Convert ToLlmRole-normalized roles into the provider's role values as needed.

3. Handle streaming and non-streaming modes
    - Support both streaming and non-streaming payloads when provider permits.
    - Ensure partial responses are broadcast correctly via SignalR when streaming.

4. Embed and normalize responses
    - Convert provider responses into ServerMessage(s) with correct SemanticRole and ContentParts.
    - Persist and broadcast assistant messages atomically.

5. Token/counting & diagnostics
    - Use the existing token counting abstractions where needed.
    - Log provider payloads at debug level for diagnostics (avoid logging secrets).

Registration & DI
- Register the adapter implementation and its embedding generator in Program.cs using scoped or singleton lifetime depending on internal state.
- Provide a resolver or factory if multiple adapters may be active (e.g., prefer kernel then fall back to OpenAI, Vertex, or Gemini).
- Ensure `IEmbeddingProvider` is resolvable for services that need to embed text (ContextWeaver, Codex, attachment indexing).

Examples of common pitfalls
- Not preserving the system message as the first history item (causes instruction loss).
- Appending client contents twice (LLMRequestBuilder uses persisted ServerMessage to avoid duplicates).
- Forgetting to map ModelSettings provider overrides (can cause surprising model behaviour).

---