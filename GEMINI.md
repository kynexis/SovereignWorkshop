# GEMINI.md - Sovereign Workshop Project Overview

This document provides a consolidated overview of the Sovereign Workshop project, intended for internal use by the Gemini CLI agent to facilitate understanding and interaction with the codebase.

## 1. Project Overview
The Sovereign Workshop is a full-stack application comprising a .NET (C#) backend server and a React (TypeScript) frontend client. Its primary purpose is to provide a chat-based interaction system with advanced AI capabilities powered by the Gemini API. The system supports real-time messaging, session management, and attachment handling, with persistent storage managed by Entity Framework Core.

## 2. Key Technologies

### Backend (SovereignWorkshopServer)
*   **.NET (C#) & ASP.NET Core:** Core framework for API and SignalR.
*   **Entity Framework Core:** ORM for database interactions.
*   **SignalR:** Real-time communication.
*   **Mscc.GenerativeAI:** Direct integration with Gemini API for AI functionalities.
*   **Gemini API:** AI integration for chat, summarization, and **embeddings (RAG)**.
*   **ChromaDB:** Vector database for Retrieval Augmented Generation (RAG).
*   **SQLite (default):** Relational database.

### Frontend (SovereignWorkshopClient)
*   **React & TypeScript:** UI development.
*   **Vite:** Fast build tool.
*   **SignalR Client:** Real-time communication with server.
*   **Axios:** HTTP client.
*   **Zustand:** State management.

## 3. Server Details (SovereignWorkshopServer)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopServer/`
*   **Purpose:** Provides RESTful APIs, manages chat sessions, messages, and attachments, and integrates with Gemini for AI functionalities, now including RAG.
*   **Key Components:**
    *   `Controllers/`: API endpoints. `ChatController` is the main entry point for new messages. `SessionsController` handles session lifecycle. `CodexController` handles RAG document uploads.
    *   `Hubs/ChatHub.cs`: SignalR hub for real-time chat.
    *   `Repositories/`: Data access abstractions. `EfSessionRepository` contains the core logic for session and message persistence.
    *   `Data/`: EF Core `DbContext` and entities.
    *   `Services/Gemini/GeminiChatClient.cs`: Concrete client for direct interaction with the Gemini API for chat.
    *   `Services/Gemini/GeminiEmbeddingGenerator.cs`: Concrete client for direct interaction with the Gemini API for embeddings.
    *   `Services/Chroma/ChromaClient.cs`: Client for interacting with the ChromaDB vector store.
    *   `Services/Chroma/CustomChromaMemoryStore.cs`: Implementation of `IMemoryStore` for ChromaDB.
    *   `Services/CodexService.cs`: Manages document chunking, embedding, and retrieval for RAG.
    *   `Utils/Gemini/RequestConverter.cs`: Handles conversion from application DTOs to `Mscc.GenerativeAI.GenerateContentRequest`.
    *   `Utils/Gemini/TokenCounter.cs`: Provides token counting and caching functionality.
*   **Configuration:** `appsettings.json` for database connection, Gemini API keys (chat and embed), ChromaDB endpoint, etc. JSON property names are deserialized case-insensitively.
*   **Running:** `dotnet run`
*   **Database Migrations:** `dotnet ef migrations add [Name]`, `dotnet ef database update`

## 4. Client Details (SovereignWorkshopClient)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopClient/`
*   **Purpose:** User interface for interacting with the server, now including RAG document upload and context display.
*   **Key Components:**
    *   `src/components/Chat.tsx`: The core component managing the chat UI, user input, and SignalR connection.
    *   `src/store/chatStore.ts`: Zustand store for managing all chat-related state.
    *   `src/types/chat.ts`: Contains the `UiMessage` interface, which defines the different message roles (`user`, `assistant`, `system`, `tool`, `developer`).
*   **Configuration:** `.env.development` (and `.env.local`) for `VITE_API_BASE_URL` and `VITE_HUB_URL`.
*   **Running:** `npm run dev`

## 5. Core Interaction Patterns
*   **First Message:** When the user sends the first message in a new session, the `ChatController` creates the `SessionEntity` in the database *first*. It then saves the `AttachmentEntity`(s) and finally enqueues the user and assistant messages for background persistence. This "parent-first" approach resolves all foreign key constraint violations.
*   **Real-time UI Updates:** The client UI is updated via SignalR broadcasts. User messages are optimistically rendered immediately upon sending and then updated by the server's broadcast. Assistant messages are displayed upon server broadcast, ensuring a single source of truth.
*   **Message Persistence:** All message persistence is handled exclusively by the server. The client no longer performs delta saving or uses `navigator.sendBeacon` for message persistence. The server broadcasts messages after they are persisted.
*   **Attachment Handling:** When attachments are uploaded, the server saves the physical file and stores a reference (`AttachmentId`) in the `MessagePartEntity` instead of the large base64 `DataUri`, optimizing database storage.
*   **Session Deletion:** When a session is deleted, the server uses a cascade delete in the database to remove all associated messages and attachments. It then deletes the corresponding session directory from the `Attachments` folder on the file system.
*   **Direct Gemini API Interaction:** The application now directly constructs `Mscc.GenerativeAI.GenerateContentRequest` objects using a custom `RequestConverter` and sends them to the `GeminiChatClient`, bypassing the `Microsoft.Extensions.AI` abstraction layer and the `AbstractionMapper`.
*   **Retrieval Augmented Generation (RAG):**
    *   **Codex Upload:** Users can upload documents (Codexes) via the `CodexController`.
    *   **Chunking & Embedding:** The `CodexService` chunks the document content and uses `GeminiEmbeddingGenerator` to create embeddings in batches (respecting API limits). These embeddings are then stored in ChromaDB via `CustomChromaMemoryStore`.
    *   **Context Retrieval:** When a user sends a message, the `CodexService` embeds the user's query and retrieves the most relevant chunks from ChromaDB. This context is then prepended to the user's message before being sent to the Gemini chat model.
    *   **Embedding Caching:** Embeddings are cached to prevent re-embedding on subsequent backend restarts, improving performance.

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

## 7. Recent Stability Fixes
The project has undergone significant refactoring to fix a cascade of bugs related to session persistence and attachment handling. Key fixes include:
*   **Resolved all Foreign Key constraint violations** by ensuring the parent `SessionEntity` is saved before any child entities (attachments, messages).
*   **Corrected `SessionId` mismatches** between the `SessionEntity` and the `SessionInternalDto` in the repository layer.
*   **Fixed client/server casing mismatch** for JSON payloads by enabling a global case-insensitive policy on the server.
*   **Eliminated `UNIQUE constraint failed` errors** by removing redundant client-side message delta saving, making the server solely responsible for message persistence.
*   **Optimized attachment storage** by storing `AttachmentId` in `MessagePartEntity` instead of large base64 `DataUri`s.
*   **Eliminated UI message duplication** by implementing optimistic rendering for user messages, which are then updated by server broadcasts, and relying solely on SignalR for assistant message updates.
*   **Fixed loss of the first message** in a new session by having the server broadcast the user's message back via SignalR.
*   **Resolved EF Core tracking exceptions** when handling duplicate attachments.
*   **Ensured complete cleanup** of physical attachment folders when a session is deleted.
*   **Stabilized SignalR connection** by preventing double-initialization in React 18's Strict Mode.
*   **Resolved `Function calling config is set without function_declarations` error** by removing the `Microsoft.Extensions.AI` abstraction layer and directly constructing `Mscc.GenerativeAI.GenerateContentRequest` objects, allowing for precise tool configuration.
*   **Implemented robust Gemini Embedding:** Addressed numerous issues including `oneof field '_model' is already set` errors, `NullReferenceException`, and `403 Forbidden` by implementing manual JSON construction, proper API key handling, and client-side batching.
*   **Integrated ChromaDB:** Successfully integrated ChromaDB as a vector store, resolving `Collection ID is not a valid UUIDv4` errors, `400 Bad Request` during upsert, and race conditions during collection creation by correctly handling collection IDs, implementing robust "get or create" logic, and addressing case sensitivity in JSON serialization/deserialization.
*   **Optimized RAG Pipeline:** Ensured efficient and reliable RAG by implementing client-side batching for embeddings, caching embeddings to prevent re-processing, and refining asynchronous operations.

