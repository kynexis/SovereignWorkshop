# GEMINI.md - Sovereign Workshop Project Overview

This document provides a consolidated overview of the Sovereign Workshop project, intended for internal use by the Gemini CLI agent to facilitate understanding and interaction with the codebase.

## 1. Project Overview
The Sovereign Workshop is a full-stack application comprising a .NET (C#) backend server and a React (TypeScript) frontend client. Its primary purpose is to provide a chat-based interaction system with advanced AI capabilities powered by the Gemini API. The system supports real-time messaging, session management, and attachment handling, with persistent storage managed by Entity Framework Core.

## 2. Key Technologies

### Backend (SovereignWorkshopServer)
*   **.NET (C#) & ASP.NET Core:** Core framework for API and SignalR.
*   **Entity Framework Core:** ORM for database interactions.
*   **SignalR:** Real-time communication.
*   **Gemini API:** AI integration for chat, summarization, embeddings.
*   **SQLite (default):** Relational database.

### Frontend (SovereignWorkshopClient)
*   **React & TypeScript:** UI development.
*   **Vite:** Fast build tool.
*   **SignalR Client:** Real-time communication with server.
*   **Axios:** HTTP client.
*   **Zustand:** State management (inferred).

## 3. Server Details (SovereignWorkshopServer)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopServer/`
*   **Purpose:** Provides RESTful APIs, manages chat sessions, messages, and attachments, and integrates with Gemini for AI functionalities.
*   **Key Components:**
    *   `Controllers/`: API endpoints.
    *   `Hubs/ChatHub.cs`: SignalR hub for real-time chat.
    *   `Services/`: Business logic, Gemini integration (`GeminiChatClient.cs`, `GeminiSummarizer.cs`).
    *   `AbstractionMapper.cs`: Maps between `Microsoft.Extensions.AI` and `Mscc.GenerativeAI` types for Gemini API interaction.
    *   `Repositories/`: Data access abstractions, now using `SessionInternalDto` for internal session data representation.
    *   `Data/`: EF Core `DbContext` and entities.
    *   `Migrations/`: Database schema management.
    *   `Models/`: API-facing DTOs like `SessionRequestDto` and `SessionResponseDto`.
*   **Configuration:** `appsettings.json` for database connection, Gemini API key, attachment options.
*   **Running:** `dotnet run`
*   **Database Migrations:** `dotnet ef migrations add [Name]`, `dotnet ef database update`

## 4. Client Details (SovereignWorkshopClient)
*   **Location:** `/home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshopClient/`
*   **Purpose:** User interface for interacting with the server, displaying chat, sending messages, and managing attachments.
*   **Key Components:**
    *   `src/components/`: UI components (e.g., `Chat.tsx`, `MessageBubble.tsx`).
    *   `src/pages/`: Main application views (e.g., `MainPage.tsx`).
    *   `src/services/`: API and SignalR hub interaction (`api.ts`, `hub.ts`), updated to use `SessionRequestDto` and `SessionResponseDto`.
    *   `src/store/`: State management (`chatStore.ts`, `settingsStore.ts`).
    *   `src/types/`: TypeScript type definitions, now including `SessionRequestDto`, `SessionResponseDto`, and `AttachmentMetadata`.
*   **Configuration:** `.env.development` (and `.env.local`) for `VITE_API_BASE_URL` and `VITE_HUB_URL`.
*   **Running:** `npm run dev`
*   **Build:** `npm run build`
*   **Docker:** `docker build -t sovereign-workshop-client .` and `docker run -p 8080:80 ...`

## 5. Interaction Patterns
*   **RESTful API:** Client makes HTTP requests to server controllers (e.g., `/api/Chat`, `/api/Attachments`, `/api/Sessions`), now using `SessionRequestDto` for requests and receiving `SessionResponseDto` for session data.
*   **SignalR:** Client connects to `/hubs/chat` for real-time message updates (e.g., `MessageAdded`, `MessageUpdated`, `MessageDeleted`).

## 6. Development Environment
*   **Node.js:** 18+ (20+ recommended) for client.
*   **.NET SDK:** Compatible with server project (likely .NET 8.0).
*   **CORS:** Server must be configured to allow client origin (e.g., `http://localhost:5173`).

## 7. Database
*   **Type:** Relational, managed by Entity Framework Core.
*   **Default:** SQLite (`SovereignWorkshop.db`).
*   **Schema:** Defined by entities in `SovereignWorkshopServer/Data/Entities/` and managed via migrations in `SovereignWorkshopServer/Migrations/`.
*   **Cascade Deletes:** Configured for `SessionEntity` to `MessageEntity` and `AttachmentEntity` for proper cleanup.

## 8. AI Integration (Gemini)
*   **Server-side:** Integrated in `SovereignWorkshopServer/Services/Gemini/`.
*   **Functionality:** Token counting, summarization, context weaving, chat client.
*   **Authentication:** Requires a Gemini API key configured in `appsettings.json`.

## 9. Recent Architectural Refinement
The project recently underwent a significant architectural refactor to enhance clarity, maintainability, and separation of concerns. Key improvements include:
*   **Clearer DTO Separation:** Distinct Data Transfer Objects (DTOs) are now used for API contracts (`Models` namespace) and internal repository operations (`Repositories` namespace).
*   **Renamed Internal DTOs:** The internal session data DTO has been renamed from `SessionDataDto` to `SessionInternalDto` to explicitly denote its use within the repository layer.
*   **Dedicated API DTOs:** New `SessionRequestDto` and `SessionResponseDto` in the `Models` namespace provide well-defined contracts for client-server communication regarding sessions.
*   **Improved Attachment Handling:** The backend now correctly processes base64 encoded attachment data from the frontend, saving physical files and creating `AttachmentEntity` records.
*   **Robust Session Deletion:** Deleting a session now correctly cascades to delete all associated messages, message parts, and physical attachment files.

# Founder's Notes
*   **Safety Features & Design Approach** Implicitly trust that several redundant safety features are in place. When fixing problems, focus on the best, most robust fixes for overall architecture, rather than only the individual bug.
