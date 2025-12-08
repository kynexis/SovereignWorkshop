# Gemini Added Memories

This document serves as an overview of the `SovereignWorkshop` project, providing context for the Gemini CLI agent for future interactions.

## Project Overview

The `SovereignWorkshop` is a full-stack, AI-powered chat application designed for robust, real-time conversations. It features a highly configurable and observable Retrieval Augmented Generation (RAG) system with flexible support for both cloud-based (Google Gemini, Vertex AI) and local (OpenAI-compatible and kernel-backed) Large Language Models (LLMs).

The project employs a distributed, two-service architecture, formally separating real-time "Weaver" responsibilities (handled by `SovereignWorkshop.Server`) from long-term archival and knowledge stewardship "Librarian" responsibilities (handled by `SovereignWorkshop.Librarian`).

**Key Technologies:**

*   **Backend:** .NET 8, ASP.NET Core, SignalR, Entity Framework Core.
*   **AI Orchestration:** Semantic Kernel.
*   **Resilience:** Polly (v7) for transient fault handling.
*   **Frontend:** React, TypeScript, Vite, Zustand, SignalR Client.
*   **Database:** SQLite (default).
*   **AI Models / Providers:** Google Gemini, Vertex AI, OpenAI-compatible local LLMs (e.g., Ollama/KoboldCpp), and kernel-backed local models.
*   **Vector Database:** ChromaDB.

**Core Architectural Principles:**

*   **Distributed Architecture:** Separation of `SovereignWorkshop.Server` (System A, "Hot") and `SovereignWorkshop.Librarian` (System B, "Steward") services.
*   **Asynchronous Communication:** Librarian uses `POST /api/v1/retrieve` (High-Priority/Sync) and `POST /api/v1/intake` (Low-Priority/Async) endpoints.
*   **Modular Design:** Core domain definitions, Weaver logic, and Chat-related adapters are organized into separate libraries (`SovereignWorkshop.Core`, `SovereignWorkshop.Weaver`, `SovereignWorkshop.Chat`).
*   **Vendor Agnostic:** Services are built against generic interfaces to allow easy swapping of LLM providers.
*   **Rich Context Management:** Features like `ContextWeaver` for conversation summarization/archival and `ContextSynthesizer` for injecting RAG context.
*   **Genesis Document Structure:** Hierarchical knowledge schema (Book -> Part -> Section -> Artifact -> Revelation) within the Librarian.

## Building and Running the Project

To set up and run the `SovereignWorkshop` application, follow these steps:

### Prerequisites

*   **.NET SDK 8.0** or later
*   **Node.js 20** or later
*   **ChromaDB:** A running instance of ChromaDB (e.g., via Docker).
*   **LLM Backend:** Configuration for one or more of Google Gemini, Vertex AI, or local OpenAI-compatible LLM servers (e.g., Llama Server, Ollama, KoboldCpp).

### 1. Configure the Backend

Navigate to the server directory and configure your LLM provider(s), database connection, and ChromaDB endpoint in `appsettings.json` (or `appsettings.Development.json`).

```bash
cd SovereignWorkshopServer
# Edit appsettings.json or appsettings.Development.json
```

Example configuration for `appsettings.json`:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Data Source=SovereignWorkshop.db"
  },
  "Chroma": {
    "Endpoint": "http://localhost:8000"
  },
  // ... other LLM configurations as per ModelSettings.cs
}
```

### 2. Run the Backend

From the `SovereignWorkshopServer` directory, execute the following command to restore dependencies and start the backend:

```bash
dotnet run
```

### 3. Run the Frontend

In a new terminal, navigate to the client directory, install dependencies, and start the development server:

```bash
cd SovereignWorkshopClient
npm install
npm run dev
```

The client application will typically be available at `http://localhost:5173`.

## Development Conventions

*   **Vendor-Agnostic Architecture:** Core services (summarization, token counting, embeddings) are built against generic interfaces (`ISummarizer`, `ITokenCountingClient`, `IEmbeddingProvider`), promoting modularity and interchangeability of LLM providers.
*   **API Resilience:** Cloud-based LLM calls are protected by advanced Polly policies (Retry, Timeout, Circuit Breaker) to ensure stability.
*   **Real-time Communication:** SignalR is the primary mechanism for instant message delivery and UI updates, replacing traditional REST POST requests for core message handling.
*   **Conversation Memory Management:** The `ContextWeaver` service actively manages conversation length, archives older parts of a conversation, and persists condensed summaries into the vector store for long-term memory.
*   **Context Synthesis:** A dedicated `ContextSynthesizer` service handles the integration of user prompts with retrieved RAG chunks to produce injected context, distinct from the `ContextWeaver`'s memory/archival duties.
*   **Unified Message Model:** A streamlined `ServerMessage` DTO on the backend and `ClientRequestModel` on the frontend, alongside a `MessageMapper` class, standardize message handling and role normalization.
*   **Attachment Handling:** A `AttachmentProcessor` service cleanly separates attachment processing from general request handling.
*   **Expanded Role Handling:** New semantic roles like `Developer`, `Error`, `Notification`, and `Diagnostics` are supported and normalized for LLM consumption.
*   **Per-Adapter Embedding Generators:** Each LLM adapter typically has a corresponding embedding generator class (e.g., `OpenAiEmbeddingGenerator`, `KernelEmbeddingGenerator`), allowing provider-specific embedding logic while adhering to the common `IEmbeddingProvider` interface.
*   **Enhanced Diagnostics:** The system includes diagnostic endpoints and logging for visibility into RAG operations, synthesized context, and adapter health.
*   **Session Persistence:** Chat history, model settings, and user preferences are saved to the database.
*   **Backend Migration:** The inference backend has been migrated from Ollama to `llama-server` to enable GBNF grammars and parallel slot processing.
*   **Upcoming Phases:** Future development includes a local multi-modal attachment pipeline (Phase 4), IDE integration with an Emissary plugin (Phase 5), and a Plan/Act mode for autonomous agent operations (Phase 6).