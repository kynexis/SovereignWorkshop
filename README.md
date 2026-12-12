# Sovereign Workshop

"⚠️ Archive / As-Is Notice: This project was an experimental, solo-developed AI workbench built for personal learning and workflow experimentation. It is provided as-is for educational and reference purposes and is not actively maintained."

An AI-powered development environment for autonomous, agentic coding. Sovereign Workshop combines real-time chat, in-browser code editing, terminal access, Git source control, and a full RAG pipeline — all orchestrated by a local LLM with no cloud dependencies.

Built on a two-node distributed architecture that separates low-latency inference from background archival and retrieval.

---

## System Architecture

```
         System A ("Hot" Node)                              System B ("Steward" Node)
  ┌──────────────────────────────────────┐      ┌──────────────────────────────────────┐
  │ SovereignWorkshop.Server             │      │ SovereignWorkshop.Librarian          │
  │ SovereignMCPServer                   │      │ ChromaDB                             │
  │                                      │ HTTP │ Weaver.Api                           │
  │ LLM: Qwen3.6 27B (llama-server)      │◄────►│ Embedding: bge-large-en-v1.5 (TEI)   │
  │ 2 slots × ~90k context               │      │ Reranker: gte-reranker-modernbert    │
  │                                      │      │ Archival LLM: Qwen3.5 4B             │
  └──────────────┬───────────────────────┘      └──────────────────────────────────────┘
                 │
        ┌────────┴────────┐
        │  Web Client     │  SovereignEmissary
        │  (port 5173)    │  (IDE Plugin)
        └─────────────────┘
```

| Node | Hardware | Services | GPU |
|---|---|---|---|
| **System A** (Hot) | Primary workstation | Server, MCP Server, llama-server | RTX 3090 + 3080 |
| **System B** (Steward) | Secondary machine | Librarian, ChromaDB, Weaver.Api, TEI | GTX 1080 Ti |

---

## Project Map

| Project | Role |
|---|---|
| [`SovereignWorkshop.Server`](SovereignWorkshop.Server/) | Orchestrator — SignalR hubs, REST API, chat pipeline, agentic execution |
| [`SovereignWorkshop.Client`](SovereignWorkshop.Client/) | React + TypeScript frontend — chat, editor, terminal, Kanban, Git |
| [`SovereignWorkshop.Librarian`](SovereignWorkshop.Librarian/) | Archival service — RAG retrieval, async intake, ChromaDB management |
| [`SovereignWorkshop.Weaver.Api`](SovereignWorkshop.Weaver.Api/) | Context weaving — summarization, synthesis, batch migration |
| [`SovereignWorkshop.Core`](SovereignWorkshop.Core/) | Shared domain — models, interfaces, DTOs, config, background queue |
| [`SovereignWorkshop.Adapters`](SovereignWorkshop.Adapters/) | LLM adapter — `LlamaServerAdapter`, `TeiEmbeddingProvider`, `LlamaServerEmbeddingProvider` |
| [`SovereignWorkshop.Utils`](SovereignWorkshop.Utils/) | Shared utilities — `LLMRequestBuilder`, `MessageMapper`, `SlotQueueManager`, `ResilientHttpClientFactory`, `TokenEstimator`, `StreamingSentenceSplitter` |
| [`SovereignWorkshop.Illuminator`](SovereignWorkshop.Illuminator/) | **DEPRECATED** — was attachment vision/description service; current models have integrated vision |
| [`SovereignMCPServer`](SovereignMCPServer/) | MCP protocol server — web search, file tools, codebase exploration |
| [`SovereignEmissary`](SovereignEmissary/) | Kotlin IDE plugin — Rider/IntelliJ integration |
| [`SovereignWorkshop.Tests`](SovereignWorkshop.Tests/) | xUnit + Moq test suite |

---

## Core Features

### Real-Time Chat

SignalR-driven streaming with native token-by-token delivery. The `ChatRequestHandler` pipelines every message through attachment processing, RAG retrieval, tool resolution, preemptive archival, and LLM invocation — all streamed back to the client.

### Retrieval-Augmented Generation

Sessions link to ChromaDB collections. On each chat turn, the Server queries the Librarian for relevant context, builds a focus chain, and injects synthesized knowledge into the LLM request. When context exceeds 90k tokens, oldest messages are automatically archived to long-term memory.

### Agentic Code Execution

A multi-agent system with checkpoint/rollback for safe autonomous coding:

- **Strategist** (Slot 0) — interactive planning and blueprint creation
- **Observer** (Slot 0) — pre-flight grounding, compiler error analysis, milestone review
- **Artificer** (Slot 1) — executes edits via MCP tools with file-level undo/redo

### In-Browser Code Editor

Monaco editor with LSP support, virtual file system, dirty tracking, and Git diff viewing. Files are synced to the workspace via REST API, with real-time change notifications through the `EditorHub`.

### Terminal & Git

PTY-based shell terminal (bash) with real-time I/O over SignalR, plus full Git operations — status, commit, branches, merge, rebase, conflict resolution, push/pull — all accessible from the UI.

> **⚠️ Security Note:** The terminal spawns a real OS process that runs as the server's user. If the server runs as root, the terminal provides root shell access. Set `Terminal:Enabled` to `false` in `appsettings.json` to disable. See `SovereignWorkshop.Server/README-Server.md` for details.

### Task Management

Kanban board with drag-and-drop, priority levels, labels, and assignees. Tasks are persisted to SQLite and broadcast via SignalR.

---

## About This Repository

This repository is published as a **portfolio piece and reference implementation**. Sovereign Workshop was built and run as a personal system on a two-machine GPU setup — it is not packaged as a turnkey application, and the repo reflects that:

- The two nodes address each other by internal hostnames (e.g. `archivist`) rather than portable service discovery
- Inference depends on local model files (GGUF weights served via llama.cpp and HuggingFace TEI) that are not included
- Development used a machine-local NuGet feed that is not checked in; a clean restore uses nuget.org

The services are decoupled enough to read and study independently — the sub-READMEs linked below document the full architecture, API surface, and design decisions.

### Runtime Shape (reference)

At runtime the Server expects these services:

| Service | Endpoint | Required For |
|---|---|---|
| llama-server | `localhost:8080` | LLM inference |
| Librarian | `archivist:5000` | RAG retrieval, archival |
| TEI (embedding) | `archivist:8082` | Vector generation |
| ChromaDB | `archivist:8000` | Vector store |

Only llama-server is a hard requirement; all RAG-related services are optional and configurable. Configuration lives in each service's `appsettings.json`, with secrets loaded from `.env` via `DotNetEnv`.

---

## Architecture Highlights

### Chat Pipeline

```
User Message → Attachment Processing → RAG Retrieval → Tool Resolution
    → Preemptive Archive (if >90k tokens) → LLM Request Build
    → LLM Execution (agentic loop / streaming / single)
    → TTS (optional) → Background Persistence → Client Broadcast
```

### Resilience

All HTTP calls use Polly policies with timeout, retry, and circuit breaker layers:

| Path | Timeout | Retry | Circuit Breaker |
|---|---|---|---|
| RAG retrieval | 8s | 2× exponential | 3 failures / 30s |
| Archival intake | 30s | 1× | 5 failures / 60s |
| Tool execution | 20s | 1× | 3 failures / 30s + bulkhead |

### Database

- **Server**: SQLite at `SovereignWorkshop.db` — sessions, messages, attachments, tasks, collection links
- **Librarian**: SQLite at `librarian.db` — hierarchical Genesis model (`Book → Part → Section → Artifact / Revelation`)
- **ChromaDB**: long-term vector store + per-session short-term memory collections (`session_{sessionId}`) for `SessionSummary` entities

### LLM Adapter Pattern

All adapters implement `ILLMClient` in `SovereignWorkshop.Core`. Resolution at DI time based on `LlmSettings`. Currently uses `SlotQueuedLLMClient` wrapping `LlamaServerAdapter` for local llama.cpp inference with per-slot request queuing.

---

## Detailed Documentation

- **Server**: See [`SovereignWorkshop.Server/README-Server.md`](SovereignWorkshop.Server/README-Server.md) for REST API surface, SignalR hub contracts, service internals, and configuration.
- **Client**: See [`SovereignWorkshop.Client/README-Client.md`](SovereignWorkshop.Client/README-Client.md) for component structure, state management, and frontend architecture.
- **Full Architecture Reference**: See [`SovereignWorkshop-Architecture-Reference.md`](SovereignWorkshop-Architecture-Reference.md) for slot allocation, handoff protocol, state management, and domain contracts.

---

## License

Released under the [MIT License](LICENSE). Third-party dependencies and their licenses are inventoried in [THIRD-PARTY-LICENSES.md](THIRD-PARTY-LICENSES.md).

---

## Tech Stack

| Layer | Technology |
|---|---|
| Backend | .NET 8, ASP.NET Core, SignalR, EF Core, SQLite |
| Frontend | React, TypeScript, Vite, Zustand, Monaco Editor, xterm.js |
| LLM | llama.cpp (llama-server), Qwen3.6 27B, Qwen3.5 4B |
| Embeddings | TEI — bge-large-en-v1.5, gte-reranker-modernbert-base |
| Vector Store | ChromaDB |
| Resilience | Polly (timeout, retry, circuit breaker, bulkhead) |
| Git | LibGit2Sharp |
| Audio | Whisper.net (STT), Chatterbox (TTS) |
| MCP | Custom stdio + HTTP transport |
| Testing | xUnit, Moq |
