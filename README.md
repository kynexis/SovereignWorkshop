# Sovereign Workshop

Sovereign Workshop is a full-stack, AI-powered chat application designed for robust, real-time conversations. It features a .NET (C#) backend with SignalR and a React (TypeScript) frontend, leveraging the Gemini API for advanced AI capabilities.

The system is built for stability and extensibility, featuring persistent session storage, file attachments, and a clear separation between conversational and system-level messages.

## Key Technologies

*   **Backend:** .NET 8, ASP.NET Core, SignalR, Entity Framework Core
*   **Frontend:** React, TypeScript, Vite, Zustand, SignalR Client
*   **Database:** SQLite (default, easily configurable)
*   **AI:** Google Gemini API

## Core Features

*   **Real-time Chat:** Instant message delivery and UI updates via SignalR.
*   **Session Persistence:** Chat history is saved to a database, a
*   **File Attachments:** Users can attach files (e.g., images) to messages. These are stored on the server's file system, with metadata in the database.
*   **AI Integration:** Server-side integration with the Gemini API for generating chat responses.
*   **Metadata & Context Control:** A role-based system (`user`, `assistant`, `tool`, `system`, `developer`) with `isSacred` and `isForModel` flags ensures that only relevant messages are sent to the AI, preventing context pollution from system or developer messages.
*   **Robust Cleanup:** Deleting a session performs a full cascade delete in the database and removes the associated physical attachment folder from the file system.

## Getting Started

### Prerequisites

*   **.NET SDK 8.0** or later
*   **Node.js 20** or later
*   **Gemini API Key:** You must have a valid API key from Google AI Studio.

### 1. Configure the Backend

1.  Navigate to the server directory:
    ```bash
    cd SovereignWorkshopServer
    ```
2.  Create a `.env` file by copying the example:
    ```bash
    cp .env.example .env
    ```
3.  Edit the `.env` file and add your Gemini API key:
    ```
    GEMINICHAT__APIKEY="YOUR_GEMINI_API_KEY_HERE"
    ```
    *Note: The double underscore `__` is used to map to the `:` in the C# configuration (`GeminiChat:ApiKey`).*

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