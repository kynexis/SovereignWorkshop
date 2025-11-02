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
    *   `Interfaces/`: Defines all major abstractions for services and clients (`ILLMClient`, `IAttachmentProcessor`, etc.).
    *   `Services/Adapters/`: Home to `ILLMClient` implementations (`GeminiClientAdapter`, `SKClientAdapter`) that connect to external LLM services.
    *   `Services/`: Core application logic like `AttachmentProcessor` and `ContextWeaver`.
    *   `Controllers/`: API endpoints.
        *   `ChatController`: Accepts the `ClientRequestDto`, orchestrates attachment processing, RAG, and delegates to the `LLMRequestBuilder` before sending the request to the active `ILLMClient`.
    *   `Repositories/`: Data access abstractions (`EfSessionRepository`, `EfMessageRepository`).
    *   `Data/`: EF Core `DbContext` and entities.
    *   `Models/`: Contains all data transfer objects, organized into subdirectories.
        *   `Requests/ClientRequestDto.cs`: The primary transport DTO from client to server, containing message parts and provider-agnostic `ModelSettings`. Replaces the old `CreateMessageRequest`.
        *   `Requests/ModelSettings.cs`: Grouped, provider-agnostic settings (PromptSettings, ToolSettings, ProviderOverrides) for controlling LLM generation.
        *   `Requests/LLMRequest.cs`: The canonical, internal request object created by the `LLMRequestBuilder`. It contains the complete message history and `ModelSettings` and is the single source of truth fed to `ILLMClient` adapters.
        *   `Domain/ServerMessage.cs`: The persisted domain message type. It is the canonical source for conversation history.
    *   `Utils/`: Utility classes.
        *   `LLMRequestBuilder.cs`: Constructs the canonical `LLMRequest` from the client DTO and persisted session history, ensuring no duplicate messages.
        *   `AdapterMappingHelper.cs`: Centralizes precedence rules and validation for mapping `ModelSettings` to provider-specific fields.

*   **Configuration:** `appsettings.json` for database connection, LLM settings (API keys, endpoints, model names), ChromaDB endpoint, etc.

## 4. Client Details (SovereignWorkshopClient)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopClient/`
*   **Key Components:**
    *   `src/types/chat.ts`: Contains the primary `ClientRequestModel` (the TypeScript mirror of the server's `ClientRequestDto`) and `ClientModelSettings`.
    *   `src/services/api.ts`: The service responsible for POSTing the `ClientRequestDto` to the backend.
    *   `src/store/`: Zustand stores for managing chat, settings, and Gemini-specific state.

## 5. Core Interaction Patterns & Request Flow
The message processing pipeline is designed to be vendor-agnostic and clearly separates concerns.

1.  **Client Request:** The frontend builds and POSTs a `ClientRequestDto` to the `ChatController`. This DTO contains the message content and `ModelSettings` (provider-agnostic settings for temperature, tools, etc.).
2.  **Controller Orchestration:** The `ChatController` receives the `ClientRequestDto`.
    *   It first calls the `IAttachmentProcessor` to handle any file attachments, persisting them and replacing inline data with metadata references.
    *   The controller then persists the new user message as a `ServerMessage` entity.
    *   If the session is linked to a RAG collection (Codex), it retrieves relevant context and uses the `IContextWeaver` to process it.
3.  **Canonical Request Building:** The controller delegates to the `LLMRequestBuilder`.
    *   This builder constructs a canonical `LLMRequest` object.
    *   The history for this request is built from the persisted `ServerMessage` history for the session, ensuring there are no duplicates. System instructions and RAG context are injected at the correct positions.
4.  **Adapter Layer:** The `LLMRequest` is passed to the currently configured `ILLMClient` adapter (e.g., `GeminiClientAdapter` or `SKClientAdapter`).
    *   The adapter is responsible for mapping the provider-agnostic `LLMRequest` (including `ModelSettings` and message roles) into a provider-specific payload.
    *   The `AdapterMappingHelper` is used here to apply precedence rules and validate settings (e.g., temperature, top_p).
5.  **Persistence & Broadcast:** The adapter's response is transformed into a `ServerMessage` for the assistant's reply, which is then persisted to the database and broadcast via SignalR to all connected clients.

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
*   **New Request Pipeline:** Replaced the old `CreateMessageRequest` and `MessageMapper` flow with a more robust pipeline centered around `ClientRequestDto`, `LLMRequestBuilder`, and a canonical `LLMRequest`.
*   **Provider-Agnostic Settings:** Introduced `ModelSettings` to decouple client-side controls from provider-specific implementation details.
*   **Centralized Mapping & Validation:** Created `AdapterMappingHelper` to provide a single, reliable source for applying and validating LLM settings.
*   **Canonical History:** The `LLMRequestBuilder` now uses the persisted `ServerMessage` history as the single source of truth, eliminating message duplication bugs.
*   **Dedicated Attachment Service:** Created `IAttachmentProcessor` to decouple attachment handling from the `ChatController`.
*   **Simplified Session State:** Removed `ConfiguredModelName` from the `SessionEntity`. The active model is now a global, backend-configured setting.
*   **Organized Models:** The server-side `Models` directory has been reorganized for clarity.