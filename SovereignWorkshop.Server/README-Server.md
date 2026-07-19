# SovereignWorkshop.Server

The **orchestrator and real-time API server** for SovereignWorkshop. Runs on System A ("Hot" node) and coordinates all live chat, agentic execution, tool use, and workspace operations.

| | |
|---|---|
| **Port** | 5275 (HTTP), 7116 (HTTPS) |
| **Framework** | .NET 8.0 Web API |
| **Database** | SQLite via EF Core (`SovereignWorkshop.db`) |
| **Real-time** | SignalR (JSON protocol) |
| **Role** | Composition root — wires all services, adapters, and external clients |

---

## Architecture

The Server sits at the center of the two-node topology. It handles all user-facing interactions and delegates background work to System B services.

```
Client (browser / IDE plugin)
        │
        ▼
  ┌─────────────┐
  │   Server    │  ← this project
  │  (port 5275)│
  └──────┬──────┘
         │
    ┌────┴────┬──────────────┬──────────────┐
    ▼         ▼              ▼              ▼
 Llama      Librarian      Weaver.Api      MCP Server
 Server     (System B)     (System B)      (local stdio)
```

### Core Responsibilities

1. **Chat orchestration** — `ChatRequestHandler` pipelines every user message through attachment processing, RAG retrieval, tool resolution, preemptive archival, LLM invocation, and TTS.
2. **SignalR hubs** — three hubs (`ChatHub`, `TerminalHub`, `EditorHub`) provide real-time streaming to the web client and IDE plugin.
3. **Agentic execution** — `AgenticExecutor` runs multi-iteration LLM + tool-call loops. `ArtificerHandler` and `ObserverHandler` orchestrate autonomous code editing with checkpoint/rollback.
4. **Workspace operations** — REST controllers for file CRUD, Git operations, session management, attachments, and diagnostics.
5. **LSP bridge** — custom middleware spawns language server processes and bridges them over WebSocket for IDE integration.

---

## Project Structure

```
SovereignWorkshop.Server/
├── Program.cs                      # Entry point, DI wiring, middleware pipeline
├── GlobalUsings.cs                 # Global using directives
├── appsettings.json                # Configuration defaults
├── Controllers/                    # 13 REST controllers
├── Hubs/                           # 3 SignalR hubs
├── Services/
│   ├── ChatRequestHandler.cs       # Core chat orchestration (~1075 lines)
│   ├── Agentic/                    # Agentic execution framework
│   ├── MCP/                        # MCP protocol integration
│   ├── Terminal/                   # Slash command routing + 14 handlers
│   ├── BackgroundWorkers/          # Background hosted services
│   ├── LSP/                        # Language server WebSocket bridge
│   └── AudioProcessing/            # Whisper STT + Chatterbox TTS
├── Clients/                        # HTTP clients for remote services
├── Data/                           # EF Core DbContext + entities
├── Repositories/                   # Session and Task repositories
├── Policies/                       # Polly resilience policies
├── Storage/                        # Attachment file persistence
├── Models/                         # Request/response DTOs
├── Migrations/                     # EF Core migrations (9 total)
├── Prompts/                        # Agent role prompt templates
└── Attachments/                    # Uploaded file storage
```

---

## API Surface

### REST Controllers

| Controller | Route Prefix | Purpose |
|---|---|---|
| `SessionsController` | `/api/Sessions` | Session CRUD, message append/delete, system instructions |
| `AttachmentsController` | `/api/Attachments` | File upload, list, download |
| `FilesController` | `/api/v1/files` | Workspace file tree, content CRUD, rename, delete |
| `GitController` | `/api/git` | Full Git operations (status, commit, log, diff, branches, merge, rebase, push, pull) |
| `AgentController` | `/api/Agent` | Autonomous agent exploration with tool iteration |
| `DiagnosticsController` | `/api/Diagnostics` | Health, queue status, RAG diagnostics, archive trigger |
| `LibrarianBridgeController` | `/api/librarian` | Collection linking, session summaries, intake proxy |
| `McpController` | `/mcp` | Tool category listing |
| `MigrationController` | `/api/v1/migration` | Batch migration uploads to Weaver |
| `PoliciesController` | `/api/admin/policies` | Circuit breaker diagnostics |
| `PromptsController` | `/api/Prompts` | System prompt composition preview |
| `TasksController` | `/api/Tasks` | Kanban task CRUD and reorder |

### SignalR Hubs

| Hub | Route | Purpose |
|---|---|---|
| `ChatHub` | `/hubs/chat` | Streaming chat, tool execution, blueprint execution |
| `TerminalHub` | `/hubs/terminal` | PTY shell terminal (bash) via Porta.Pty |
| `EditorHub` | `/hubs/editor` | File change/delete/rename broadcasts |

### WebSocket

| Path | Purpose |
|---|---|
| `/lsp/{language}` | LSP bridge for csharp, typescript, json, html, css |

---

## Chat Pipeline

The `ChatRequestHandler.StreamClientRequestAsync` method is the central pipeline. Each user message flows through:

1. **Session resolution** — retrieve or create session, auto-link ChromaDB collection
2. **Ack** — immediate response with session metadata
3. **Command routing** — intercept slash commands (`/draft-plan`, `/execute-plan`, etc.)
4. **Attachment processing** — extract inline attachments, parse text content
5. **User message broadcast** — SignalR group broadcast
6. **System instructions** — resolve session-level or incoming instructions
7. **RAG retrieval** — query Librarian for linked collections, build focus chain XML
8. **Image preload** — load image attachments for native vision models
9. **Tool configuration** — resolve tool categories, build Hermes tool definitions
10. **Preemptive archive** — if token count > 90k, archive oldest messages to Librarian
11. **LLM request build** — compose full request via `LLMRequestBuilder`
12. **LLM execution** — agentic loop (with tools), streaming, or non-streaming
13. **TTS pipeline** — sentence-split and dispatch to Chatterbox TTS (if enabled)
14. **Background persistence** — enqueue message persistence to SQLite
15. **Final broadcast** — broadcast assistant message to group

---

## External Service Communication

| Service | Client | Base URL | Purpose |
|---|---|---|---|
| **Librarian** | `LibrarianClient` | `http://archivist:5000` | RAG retrieval, archival intake, collection management |
| **Weaver.Api** | `WeaverApiClient` | `http://archivist:5031` | Context weaving, migration, synthesis |
| **Llama Server** | `LlamaServerAdapter` | `http://localhost:8080` | Local LLM inference (Qwen3.6 27B) |
| **TEI** | `TeiEmbeddingProvider` | `http://archivist:8082` | Text embedding generation |
| **MCP Server** | `McpService` | stdio / `http://localhost:7070` | Tool execution (SovereignLocal, DuckDuckGo) |
| **Chatterbox TTS** | `ChatterboxTtsClient` | `http://localhost:4123` | Text-to-speech |

All HTTP clients use **Polly resilience policies** with timeout, retry, and circuit breaker layers.

### Resilience Policies

| Policy | Timeout | Retry | Circuit Breaker |
|---|---|---|---|
| Librarian Retrieve | 8s | 2x (200ms exp) | 3 failures / 30s |
| Librarian Intake | 30s | 1x (1s) | 5 failures / 60s |
| General HTTP | 120s | 3x (exp) | 5 failures / 60s |
| Tool Execution | 20s | 1x | 3 failures / 30s + bulkhead (4/8) |

---

## Database Schema

SQLite database with EF Core migrations. Six entity tables:

| Table | Key | Description |
|---|---|---|
| `Sessions` | `Id` (Guid) | Session metadata, ghost identity, temperature, system/custom instructions |
| `Messages` | `Id` (Guid) | Normalized messages with semantic role, archival flags |
| `MessageParts` | `Id` (Guid) | Ordered content parts per message (text, thinking, dataUri) |
| `Attachments` | `Id` (string) | File attachment metadata (path, size, session FK) |
| `SessionCollectionLinks` | composite | Many-to-many: Session ↔ ChromaDB collection |
| `Tasks` | `Id` (Guid) | Kanban tasks (title, status, priority, order) |

---

## Background Services

| Service | Type | Purpose |
|---|---|---|
| `SessionPersistenceWorker` | `BackgroundService` | Consumes `IBackgroundTaskQueue`, persists messages with scoped DI |
| `OrphanCollectionCleanupWorker` | `IHostedService` | One-time startup: cleans orphaned ChromaDB collection links |
| `WorkspaceFileWatcherService` | `IHostedService` | `FileSystemWatcher` → SignalR file change broadcasts via `EditorHub` |

---

## Agentic Execution

The agentic system enables autonomous, multi-step code operations:

- **`AgenticExecutor`** — iterative LLM + tool-call loop (up to 25 iterations), parallel tool execution, error recovery
- **`ArtificerHandler`** — blueprint execution engine on Slot 1, milestone-by-milestone with checkpoint/rollback
- **`ObserverHandler`** — pre-flight grounding, compiler error classification, milestone review gates
- **`CheckpointManager`** — file-level undo/redo for safe milestone execution
- **`ExecutionArchiver`** — post-mortem packaging of execution results to Librarian

### Terminal Commands

Slash commands routed via `CommandRouter` (14 handlers):

`/draft-plan`, `/commit-plan`, `/execute-plan`, `/undo`, `/redo`, `/archive`, `/resume`, `/restore-strategist`, `/cache`, `/help`, `/status`, `/clear`, `/skip`, `/observer`

---

## Configuration

Key configuration sections in `appsettings.json` (overridable via `.env`):

| Section | Key Setting | Default |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | SQLite path | `SovereignWorkshop.db` |
| `WorkspaceRoot` | Workspace directory | `/home/founder/SovereignKingdom/SovereignWorkshop` |
| `LlamaServer:Local:Endpoint` | LLM endpoint | `http://localhost:8080` |
| `Librarian:BaseUrl` | Librarian service | `http://archivist:5000` |
| `WeaverApi:BaseUrl` | Weaver service | `http://archivist:5031` |
| `TEI:EmbeddingEndpoint` | Embedding endpoint | `http://archivist:8082` |
| `Chroma:Endpoint` | ChromaDB | `http://archivist:8000` |
| `Attachments:MaxSizeBytes` | Max upload | 10 MB |

SignalR is configured with 20 MB max message size, 5-minute handshake timeout, and 15-second keep-alive.

### Terminal Security

The `TerminalHub` spawns a real PTY (bash shell) via **Porta.Pty**. The shell process runs with the **same privileges as the server process**. This means:

- If the server runs as `root`, the terminal provides **root shell access** to anyone who can reach the WebSocket endpoint.
- If the server runs as a non-root user, the terminal is limited to that user's permissions.

**Mitigations:**

| Control | How |
|---|---|
| Disable terminal | Set `Terminal:Enabled` to `false` in `appsettings.json` — the hub endpoint won't be registered |
| Run as non-root | Run the server process as a dedicated, unprivileged user |
| Startup warning | The server logs a `[SECURITY WARNING]` at startup if running as root with the terminal enabled |

**Configuration:**

```json
{
  "Terminal": {
    "Enabled": true
  }
}
```

When disabled, the `/hubs/terminal` SignalR endpoint is not registered, eliminating the attack surface entirely.

---

## Running

```bash
# Build
dotnet build

# Run the server (port 5275)
dotnet run --project SovereignWorkshop.Server

# Run tests
dotnet test
```

The server expects the following external services to be available at startup:
- **Llama Server** on `localhost:8080` (required for chat)
- **Librarian** on `archivist:5000` (required for RAG; startup probe is async)
- **TEI** on `archivist:8082` (required for embedding)

---

## Dependencies

### Project References

| Project | Role |
|---|---|
| `SovereignWorkshop.Core` | Shared domain models, interfaces, DTOs, config |
| `SovereignWorkshop.Adapters` | LLM adapter implementations |
| `SovereignWorkshop.Utils` | Shared utilities (LLMRequestBuilder, MessageMapper, SlotQueueManager) |
| `SovereignWorkshop.Librarian` | Archival/RAG service (cross-compiled for client usage) |
| `SovereignWorkshop.Weaver.Api` | Context weaving and synthesis |
| `SovereignWorkshop.Illuminator` | Attachment vision (deprecated) |
| `SovereignMCPServer` | MCP protocol server |

### Key NuGet Packages

`EF Core + SQLite`, `SignalR (JSON protocol)`, `Polly`, `Roslyn (CodeAnalysis)`, `Whisper.net` (STT), `LibGit2Sharp` (Git), `Scalar.AspNetCore` (API docs), `MimeTypeCore`, `NLayer`/`NVorbis` (audio)

---

## Testing

xUnit + Moq. Server-related tests live under `Tests/Server/` and `Tests/Chat/`. Use `ChatHandlerFactory` to construct `ChatRequestHandler` with mocked dependencies.

```bash
# All tests
dotnet test

# Server-specific tests
dotnet test --filter "FullyQualifiedName~Server"

# Single test file
dotnet test --filter "FullyQualifiedName~AgenticExecutorTests"
```

No integration tests currently exist — all tests use in-memory SQLite and Moq.
