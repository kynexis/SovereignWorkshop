# GEMINI.md - Sovereign Workshop Project Overview

This document provides a consolidated overview of the Sovereign Workshop project, intended for internal use by the Gemini CLI agent to facilitate understanding and interaction with the codebase.

## 1. Project Overview
The Sovereign Workshop is a full-stack application comprising a .NET (C#) backend server and a React (TypeScript) frontend client. Its primary purpose is to provide a chat-based interaction system with advanced AI capabilities powered by various Large Language Models (LLMs), now supporting both cloud-based (Gemini) and local (OpenAI-compatible) models. The system supports real-time messaging, session management, and attachment handling, with persistent storage managed by Entity Framework Core.

## 2. Key Technologies

### Backend (SovereignWorkshopServer)
*   **.NET (C#) & ASP.NET Core:** Core framework for API and SignalR.
*   **Entity Framework Core:** ORM for database interactions.
*   **SignalR:** Real-time communication.
*   **Mscc.GenerativeAI:** Direct integration with the Gemini API, used within the `GeminiClientAdapter`.
*   **Semantic Kernel:** Orchestration framework for AI plugins, planning, and LLM abstraction.
*   **Polly (v7):** Resilience and transient fault handling for external API calls.
*   **Gemini API:** Cloud-based AI integration for chat, summarization, and embeddings (RAG).
*   **OpenAI-compatible Local LLMs:** Support for local models (e.g., Llama, Mistral via Ollama/KoboldCpp) for chat and embeddings.
*   **ChromaDB:** Vector database for Retrieval Augmented Generation (RAG).
*   **SQLite (default):** Relational database.

### Frontend (SovereignWorkshopClient)
*   **React & TypeScript:** UI development.
*   **Vite:** Fast build tool.
*   **SignalR Client:** Real-time communication with server.
*   **Axios:** HTTP client.
*   **Zustand:** State management.
*   **React Markdown:** For rendering Markdown and code blocks with syntax highlighting.

## 3. Server Details (SovereignWorkshopServer)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopServer/`
*   **Purpose:** Provides RESTful APIs, manages chat sessions, messages, and attachments, and integrates with various LLMs for AI functionalities, including RAG.
*   **Key Components:**
    *   `Interfaces/`: Defines all major abstractions for services and clients.
        *   `ILLMClient.cs`: A vendor-agnostic interface for LLM chat interactions.
        *   `ITokenCountingClient.cs`: A vendor-agnostic interface for counting tokens.
        *   `ISummarizer.cs`: Abstraction for the conversation summarization service.
        *   `IAttachmentProcessor.cs`: Interface for processing and persisting message attachments.
    *   `Services/Adapters/`: Implementations that connect to external LLM services.
        *   `GeminiClientAdapter.cs`: Concrete client for direct interaction with the Gemini API for chat, token counting, and embeddings. Implements `ILLMClient` and `ITokenCountingClient`.
        *   `SKClientAdapter.cs`: Implementation of `ILLMClient` that uses Semantic Kernel to interact with configured local LLM connectors.
    *   `Services/`: Core application logic.
        *   `GenericSummarizer.cs`: A vendor-agnostic summarization service that relies on `ILLMClient` and `ITokenCountingClient`.
        *   `AttachmentProcessor.cs`: A dedicated service to process and persist attachments from incoming messages directly to the database.
    *   `Controllers/`: API endpoints.
        *   `ChatController`: The main entry point for new messages. Depends on `ILLMClient` and `IAttachmentProcessor`. Uses `MessageMapper` to construct `ServerMessage` objects.
    *   `Repositories/`: Data access abstractions. `EfSessionRepository` and `EfMessageRepository` contain the core logic for persistence.
    *   `Data/`: EF Core `DbContext` and entities.
        *   `SessionEntity`: Simplified to hold only session-specific metadata like `Name` and `CurrentGhostIdentity`. `ConfiguredModelName` has been removed.
    *   `Models/`: Contains all data transfer objects, now organized into subdirectories (`Domain`, `DTOs`, `Internal`, `Mappers`, `Requests`, `Responses`).
        *   `DTOs/ServerMessage.cs`: The primary, unified DTO for all messages handled by the server. Replaces the old `GhostChatMessage` and `GhostChatMessageDto`.
        *   `Requests/CreateMessageRequest.cs`: The primary DTO for incoming new message requests from the client.
        *   `Mappers/MessageMapper.cs`: Provides static methods for mapping between different message types (e.g., `FromCreateMessageRequest`).
    *   `Utils/Converters/`: Utility classes for converting data formats.
    *   `Utils/BackgroundQueue/`: Provides a robust background task queue for asynchronous operations like the `ContextWeaver`'s archival process.
*   **Configuration:** `appsettings.json` for database connection, LLM settings (API keys, endpoints, model names), ChromaDB endpoint, etc.

## 4. Client Details (SovereignWorkshopClient)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopClient/`
*   **Key Components:**
    *   `src/components/Chat.tsx`: The core component managing the chat UI and user input. Now includes logic to prevent message sending until initial settings are loaded.
    *   `src/components/MessageBubble.tsx`: Now uses `react-markdown` with `rehype-highlight` and `remark-gfm` to render Markdown and code blocks.
    *   `src/store/chatStore.ts`: Zustand store for managing chat-related state.
    *   `src/store/settingsStore.ts`: Manages local settings like `currentGhostIdentity` and `developerMode`. Includes a `settingsLoaded` flag to prevent race conditions.
    *   `src/store/geminiStore.ts`: A new dedicated store for managing Gemini-specific API settings and tooling flags (`useGoogleSearch`, etc.).
    *   `src/types/chat.ts`: Contains the primary `ClientRequestModel` interface and other UI-related types.

## 5. Core Interaction Patterns
*   **LLM Abstraction & Dynamic Switching:** The `ChatController` now depends on the `ILLMClient` interface. At startup, the Dependency Injection (DI) container is configured via `appsettings.json` (`LLMSettings` section) to provide either the `SKClientAdapter` (for local models) or the `GeminiClientAdapter`.
*   **Unified Message Model:** The backend now uses a single `ServerMessage` DTO for all message handling, created via `MessageMapper`. The frontend uses a corresponding `ClientRequestModel` for requests. This eliminates redundant and conflicting DTOs.
*   **Decoupled Attachment Handling:** The `ChatController` delegates all attachment processing to the `IAttachmentProcessor`, which handles saving the attachment file and persisting the `AttachmentEntity` to the database.
*   **Intelligent RAG & Context Weaving (Linked Collections):**
    *   **Collection Linking:** Sessions can now be explicitly linked to a named ChromaDB collection via the `SessionEntity.CodexCollectionName` property. This allows multiple sessions to share the same RAG knowledge base.
    *   **Retrieval:** When a user sends a message, the `ChatController` retrieves the `CodexCollectionName` from the current `SessionEntity`. If a collection is linked, the `CodexService` retrieves relevant raw context chunks from that specific ChromaDB collection.
    *   **Processing:** The `ChatController` passes these raw chunks to the `ContextWeaver`. The `ContextWeaver` then uses **Semantic Kernel's Auto Function Calling** with `FunctionChoiceBehavior.Auto` to intelligently process (synthesize, condense, filter, prioritize) the raw chunks into a single, coherent context block.
    *   **Injection:** This final, processed context block is prepended to the user's message before being sent to the active LLM via the `ILLMClient`.
*   **Automated Conversation Archival:**
    *   **Trigger:** After each turn, the `ChatController` checks the total token count of the conversation history using the `ITokenCountingClient`'s `CountTokensForMessagesAsync` method.
    *   **Execution:** If the count exceeds a threshold (e.g., 50k tokens), it triggers the `ContextWeaver` to perform its archival duties in the background using `IBackgroundTaskQueue`.
    *   **Process:** The `ContextWeaver` archives the oldest messages, generates a summary using the `ISummarizer` service, and embeds that summary back into ChromaDB as a new, retrievable memory.
    *   **Pruning:** A callback then removes the archived messages from the active conversation history, keeping the context window efficient.
*   **Client-Side State Simplification:**
    *   **Model Name:** The `activeModelName` is now treated as a read-only value derived from the backend's `LLMSettings`. It is no longer persisted per session. The frontend fetches this on startup and displays it.
    *   **Tooling Flags:** All Gemini-specific tooling flags have been moved from the generic `settingsStore` to a dedicated `geminiStore`.
    *   **Initialization:** The UI now waits for initial settings to be fetched from the backend (`settingsLoaded` flag) before allowing the user to send a message, preventing race conditions.

## 6. Message Control Flag Semantics
The client is the source of truth for the business logic that sets three critical boolean flags on each message before it is persisted. This logic is centralized in the client's data mapping functions.

*   **`IsForModel`**: Controls if the message is sent to the LLM.
    *   `true`: `user`, `assistant`, `tool`
    *   `false`: `system`, `developer`

*   **`DoNotSummarize`**: Controls if the message is excluded from summarization by the 'ContextWeaver'.
    *   `true`: `system`, `developer`, `tool`
    *   `false`: `user`, `assistant`

*   **`IsTransient`**: Controls if the message is displayed in the primary chat UI.
    *   `true`: `system`, `developer`, `tool`
    *   `false`: `user`, `assistant`
    *   **Override**: A global "Developer Mode" toggle on the client can force `IsTransient: false` for `developer` messages, making them visible for debugging.

## 7. Recent Stability Fixes & Implementations
The project has undergone a major refactoring to simplify the data model, improve maintainability, and clarify the separation of concerns.
*   **Unified Message DTO:** Replaced `GhostChatMessage`, `GhostChatMessageDto`, and other variations with a single `ServerMessage` DTO on the backend and a `ClientRequestModel` on the frontend.
*   **Centralized Mapping:** Introduced a static `MessageMapper` class to handle all conversions from requests to the internal `ServerMessage` model, simplifying the `ChatController`.
*   **Dedicated Attachment Service:** Created `IAttachmentProcessor` to decouple attachment handling from the `ChatController`, making both components cleaner.
*   **Vendor-Agnostic Abstractions:** Replaced Gemini-specific interfaces (`IGeminiTokenCountingClient`, `GeminiSummarizer`) with generic abstractions (`ITokenCountingClient`, `ISummarizer`) to allow easier integration of different LLMs.
*   **Simplified Session State:** Removed `ConfiguredModelName` from the `SessionEntity` and all related DTOs. The active model is now a global, backend-configured setting, not a session-specific one. This fixed a cascade of persistence and UI bugs.
*   **Organized Models:** The server-side `Models` directory has been reorganized into subdirectories (`Domain`, `DTOs`, `Internal`, `Mappers`, `Requests`, `Responses`) for clarity.
*   **Refined Client State:** Separated general UI settings from Gemini-specific tooling flags by creating a new `useGeminiStore`.
*   **Race Condition Fix:** Implemented a `settingsLoaded` flag to prevent the user from sending a message before essential settings (like `activeModelName`) are fetched from the backend.
*   **UI Enhancements:** Added Markdown rendering and emoji support.
