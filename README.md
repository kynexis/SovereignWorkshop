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