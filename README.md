# Sovereign Workshop

Sovereign Workshop is a full-stack, AI-powered chat application designed for robust, real-time conversations. It now features a highly configurable and observable Retrieval Augmented Generation (RAG) system, with flexible support for both cloud-based (Google Gemini) and local (OpenAI-compatible) Large Language Models (LLMs).

It features a .NET (C#) backend with SignalR and a React (TypeScript) frontend, built for stability, extensibility, and autonomy. Key capabilities include persistent session storage, file attachments, and a clear separation between conversational and system-level messages.

## Key Technologies

*   **Backend:** .NET 8, ASP.NET Core, SignalR, Entity Framework Core
*   **AI Orchestration:** Semantic Kernel (for LLM abstraction, plugins, and memory)
*   **Resilience:** Polly (v7) for transient fault handling and API call protection
*   **Frontend:** React, TypeScript, Vite, Zustand, SignalR Client
*   **Database:** SQLite (default, easily configurable)
*   **AI Models:** Google Gemini API (Chat and Embeddings), OpenAI-compatible Local LLMs (e.g., Llama, Mistral via Ollama/KoboldCpp)
*   **Vector Database:** ChromaDB

## Core Features

*   **Flexible LLM Backend:** Dynamically switch between Google Gemini and local OpenAI-compatible LLMs (like those served by Ollama or KoboldCpp) via simple configuration settings, enabling cost-effective and private AI interactions.
*   **Vendor-Agnostic Architecture:** Core services like summarization and token counting are built against generic interfaces (`ISummarizer`, `ITokenCountingClient`), making it easy to swap out underlying LLM providers.
*   **Robust API Resilience:** Cloud-based LLM calls (e.g., Gemini) are protected by advanced Polly policies (Retry, Timeout, Circuit Breaker) to ensure stability and prevent runaway API usage.
*   **Real-time Chat:** Instant message delivery and UI updates via SignalR.
*   **Intelligent RAG with Linked Collections:** Utilizes Semantic Kernel's Auto Function Calling to intelligently synthesize and inject context. Sessions can now be linked to reusable RAG collections (Codexes), allowing multiple conversations to draw from the same knowledge base.
*   **Automated Conversation Memory:** A `ContextWeaver` service automatically monitors conversation length, archives older parts of the discussion, and embeds summaries back into the vector database. This ensures a long-term, retrievable memory while keeping the active context window efficient.
*   **Decoupled & Simplified Logic:**
    *   **Unified Message Model:** A single `ServerMessage` DTO on the backend and `ClientRequestModel` on the frontend streamline all message handling.
    *   **Centralized Mappers:** A static `MessageMapper` class provides a single source of truth for converting incoming requests into the internal message format.
    *   **Dedicated Attachment Service:** A new `AttachmentProcessor` service cleanly separates attachment handling from the main chat controller logic.
*   **Metadata & Context Control:** A role-based system (`user`, `assistant`, `tool`, `system`, `developer`) with flags ensures that only relevant messages are sent to the AI, preventing context pollution from system or developer messages.
*   **Enhanced Diagnostics & Monitoring:** Dedicated diagnostic endpoints provide real-time visibility into the RAG pipeline's operation (retrieved chunks, processed context) and overall system health.
*   **Session Persistence:** Chat history and user settings (like selected Ghost Identity) are saved to a database.

## Getting Started

### Prerequisites

*   **.NET SDK 8.0** or later
*   **Node.js 20** or later
*   **ChromaDB:** A running instance of ChromaDB (e.g., via Docker).
*   **LLM Backend:** Either a **Google Gemini API Key** (for cloud-based AI) or a **local OpenAI-compatible LLM server** (e.g., Ollama, KoboldCpp) running with your preferred model.

### 1. Configure the Backend

1.  Navigate to the server directory:
    ```bash
    cd SovereignWorkshopServer
    ```
2.  Create an `appsettings.json` file (or modify `appsettings.Development.json`) to configure your LLM backend. The active model is determined by these settings and is not selectable from the UI.

    **Option A: Using Google Gemini (Cloud-based)**
    Add the following to your `appsettings.json`:
    ```json
    {
      "LLMSettings": {
        "UseGemini": true,
        "GeminiApiKey": "YOUR_GEMINI_CHAT_API_KEY_HERE",
        "GeminiModelName": "gemini-pro", // or "gemini-2.5-flash"
        "UseLocalLLM": false
      }
    }
    ```

    **Option B: Using a Local OpenAI-compatible LLM (e.g., Ollama, KoboldCpp)**
    Add the following to your `appsettings.json`:
    ```json
    {
      "LLMSettings": {
        "UseLocalLLM": true,
        "LocalLLMEndpoint": "http://localhost:11434/v1", // Adjust to your local server's OpenAI-compatible endpoint
        "LocalLLMModelName": "llama3", // The model name exposed by your local server
        "UseLocalEmbedding": false, // Set to true if your local server also provides embeddings
        "LocalEmbeddingModelName": "nomic-embed-text", // The embedding model name exposed by your local server
        "UseGemini": false
      }
    }
    ```
    *Ensure your local LLM server (e.g., Ollama or KoboldCpp) is running and accessible at the specified `LocalLLMEndpoint`.*

3.  Configure your database connection string and ChromaDB endpoint in `appsettings.json`:
    ```json
    {
      "ConnectionStrings": {
        "DefaultConnection": "Data Source=SovereignWorkshop.db"
      },
      "Chroma": {
        "Endpoint": "http://localhost:8000" // Or your ChromaDB instance URL
      }
    }
    ```

### 2. Run the Backend

1.  From the `SovereignWorkshopServer` directory, restore dependencies and run the application:
    ```bash
    dotnet run
    ```
2.  The server will start, typically on `http://localhost:5001`. It will also apply any pending database migrations on startup.

### 3. Run the Frontend

1.  In a **new terminal**, navigate to the client directory:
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
4.  Open your browser to `http://localhost:5173` (or the port indicated by Vite) to use the application. The client is pre-configured to connect to the backend running on port 5001.

## Architecture & Request Flow (Refactor Notes)

This project recently refactored the message/LLM pipeline to clearly separate concerns and make adapter implementation vendor-agnostic. This section documents the runtime flow, the important types introduced, responsibilities of each layer, and tips for testing and extending adapters.

High-level runtime flow
1. Client → Server
    - Frontend builds and POSTs a ClientRequestDto (transport DTO) to the Chat API.
    - ClientRequestDto contains:
        - contents[] (message parts)
        - semanticRole, ghostIdentity, clientMessageId, sessionId, etc.
        - modelSettings (optional): grouped, provider-agnostic settings (PromptSettings, ToolSettings, ProviderOverrides)

2. Controller (ChatController)
    - Accepts ClientRequestDto directly (no more CreateMessageRequest).
    - Resolves or creates the session.
    - Calls the AttachmentProcessor to persist attachments and replace inline data with attachment metadata.
    - Builds a ServerMessage (persisted domain message) from the processed content and appends it to the session history.
    - Optionally runs RAG (Codex/Chroma) to retrieve context and asks ContextWeaver to produce processed context to inject into the prompt.
    - Delegates LLM payload creation to LLMRequestBuilder.

3. Canonical LLMRequest construction (LLMRequestBuilder)
    - LLMRequestBuilder.BuildFromClientDto constructs a canonical LLMRequest:
        - ModelSettings (grouped/persistent settings used by adapters).
        - History: system message (if present) -> session messages (persisted, filtered for IsForModel) -> (no duplicate client message appended).
    - Important: the builder uses the persisted ServerMessage history as the canonical source for conversation order. This prevents duplicate messages in the history.

4. Adapter layer (ILLMClient implementations)
    - Each adapter receives an LLMRequest and is responsible for:
        - Mapping ModelSettings → provider-specific generation fields (temperature, top_p, max_tokens, stop sequences, streaming, tooling flags).
        - Mapping LLMMessage.Role → provider role enum/string (preserve "system" explicitly).
        - Serializing and sending the provider request and converting the provider response into LLMResponse / ServerMessage.
    - Common adapters:
        - SKClientAdapter (Semantic Kernel wrapper; used for local OpenAI-compatible endpoints via SK)
        - GeminiClientAdapter (Google Gemini API)
    - AdapterMappingHelper centralizes precedence rules and clamping/validation for prompt settings.

5. Persist & Broadcast assistant reply
    - Adapter responses are transformed into ServerMessage assistant DTOs and:
        - Persisted (append to session)
        - Broadcast via SignalR to connected clients
        - Returned to the HTTP client reply

Key types introduced / purpose
- ClientRequestDto (transport)
    - The minimal, explicit client-to-server payload (TS interface mirrored by server-side ClientRequestDto C# record).
    - Includes ClientModelSettings (prompt/tools/provider overrides).

- ModelSettings (server)
    - Grouped, provider-agnostic settings:
        - PromptSettings: temperature, top_p, top_k, max_tokens, presence/frequency penalties, stop, stream, etc.
        - ToolSettings: generic flags (useWebSearch, useCodeExecution, useGrounding, ...).
        - ProviderOverrides: small blocks for provider-specific overrides when necessary.

- LLMRequest (runtime canonical)
    - History: ordered List<LLMMessage> (role + content)
    - ModelSettings: embedded (PromptSettings + ToolSettings + ProviderOverrides)
    - This object is the single source-of-truth fed to adapters.

- ServerMessage (domain/persistence)
    - Persisted message type stored in sessions. Used to populate LLM history in LLMRequestBuilder.

- AdapterMappingHelper
    - Helper that applies precedence rules (provider override -> generic prompt setting -> adapter default), clamps/validates values, and logs ignored/unsupported flags.

Important implementation details & conventions
- System messages
    - The controller/LLMRequestBuilder ensures system instructions are added as the first history entry (Role = "system"). Adapters must preserve this role when translating to provider requests.

- Single canonical history
    - All history entries in LLMRequest come from persisted ServerMessage entries plus explicit system/context injection. Do not append client.contents a second time — that caused duplicate user messages.

- Where to map model settings
    - The canonical ModelSettings is built in LLMRequestBuilder (from ClientRequestDto.modelSettings or server defaults). Adapters map those settings into provider-specific request payloads and perform range checks/clamping.

- Attachment handling
    - AttachmentProcessor takes ClientRequestDto.contents, saves inline data URIs to the attachment store, persists attachment entities, and returns ServerMessageContentParts containing AttachmentId references for persistence.

- RAG flow (Codex/ContextWeaver)
    - If the session is linked to a Codex collection, controller queries codex service for relevant chunks, sends them to ContextWeaver for processing, and injects the processed context into the message contents (so LLMRequestBuilder includes it). The injected context is placed before the user message in the session history.

Testing & validation
- Unit tests to add / maintain:
    - LLMRequestBuilder: ensure ordering is system → context → history and no duplicates.
    - AdapterMappingHelper: verify precedence and clamps for temperature/top_p/max_tokens/top_k.
    - SKClientAdapter and GeminiClientAdapter: mock provider calls and assert payloads preserve system message and mapped settings.
    - AttachmentProcessor: ensure inline data URIs become attachments and placeholders appear in persisted ServerMessageContentParts.

- Manual checks (debugging)
    - Log llmRequest.History just before sending to adapter (sessionId, clientMessageId included in logs).
    - Log final provider payload in each adapter (debug level) before sending to the external service; this is useful for debugging role or setting mismatches (e.g., local LLM seeing user vs system).

Migration & backward-compat notes
- During the refactor we retained a compatibility mapping for a short time. The final shape now uses ClientRequestDto (transport) and no longer uses CreateMessageRequest. If any older endpoints or helpers remain, remove or update them to use ClientRequestDto.
- Keep client & server modelSettings shape in sync. The TS ClientModelSettings mirrors C# ModelSettings prompt/tools shapes; keep naming intentionally similar (but domain types differ).

Extending: adding a new adapter
1. Implement ILLMClient for the provider.
2. Use AdapterMappingHelper.MapCorePromptSettings to extract mapped values and ApplyToolFlags for tooling.
3. Map LLMRequest.History -> provider messages, preserving "system".
4. Map ModelSettings -> provider generation fields and validate ranges.
5. Log final request payload (debug) and return normalized LLMResponse.

Operational suggestions
- Keep debug logging for a short period after deployment (sessionId, clientMessageId).
- Add a health/diagnostics endpoint for quick checks of:
    - Codex connectivity / collections
    - Adapter availability (Gemini / Local LLM)
    - Token counting heuristics
- Add metrics around adapter latencies and 502/5xx rates.
- If adding new provider-specific settings, prefer provider overrides grouped under ModelSettings.Provider, not top-level spread fields. Document the override in the README and adapter README.
- When adding UI controls for model settings, add them to the ClientModelSettings and update api.ts to include them in ClientRequestDto.modelSettings.
---