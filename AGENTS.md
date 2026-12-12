# SovereignWorkshop — Agent Instructions

## Quick Start

```bash
# Build the full solution
dotnet build

# Run tests (xUnit)
dotnet test

# Run a single test file
dotnet test --filter "FullyQualifiedName~LlamaServerAdapterTests"

# Run the backend server (port 5275 HTTP)
dotnet run --project SovereignWorkshop.Server

# Run the frontend dev server (port 5173, proxies to server)
cd SovereignWorkshop.Client && npm install && npm run dev
```

## NuGet

No `NuGet.config` is checked in — restore uses the default nuget.org feed. (The original development machine used a machine-local feed via a gitignored `NuGet.config`; remove any such local file before restoring.)

## System Topology

Two-node distributed architecture. Services are split to isolate low-latency inference from background archival.

| Node | Role | Services | GPU | LLM |
|---|---|---|---|---|
| **System A** ("Hot") | Orchestrator, real-time chat | `SovereignWorkshop.Server`, `SovereignMCPServer` | 3090 + 3080 | Qwen3.6 27B via llama-server (3 slots, ~100k context each) |
| **System B** ("Steward") | Archival, retrieval, vector store | `SovereignWorkshop.Librarian`, `ChromaDB`, `Weaver.Api` | 1080TI | Qwen3.5 4B (Librarian decisions), TEI embedding + reranker |

## Project Map

| Project | Role |
|---|---|
| `SovereignWorkshop.Server` | System A — SignalR hub, ChatRequestHandler, REST controllers. Port 5275. |
| `SovereignWorkshop.Librarian` | System B — archival/knowledge service. EF Core + ChromaDB. `/api/v1/retrieve` (sync) and `/api/v1/intake` (async, returns 202). |
| `SovereignWorkshop.Weaver.Api` | System B — ContextWeaver, ContextSynthesizer, BatchProcessor, SessionSummarizer. |
| `SovereignWorkshop.Core` | Shared domain: models (`Book`/`Part`/`Section`/`Artifact`/`Revelation`), interfaces (`ILLMClient`, `IEmbeddingProvider`, etc.), DTOs, config. No DB dependencies. |
| `SovereignWorkshop.Adapters` | LlamaServerAdapter, GeminiClientAdapter, VertexClientAdapter, KernelClientAdapter, TeiEmbeddingProvider. |
| `SovereignWorkshop.Utils` | Shared utilities: LLMRequestBuilder, MessageMapper, ResilientHttpClientFactory, SlotQueueManager. |
| `SovereignWorkshop.Illuminator` | **DEPRECATED** — was attachment vision/description service; current models have integrated vision. |
| `SovereignMCPServer` | System A — MCP protocol server for tool integration (web search, file tools). |
| `SovereignWorkshop.Client` | React + TypeScript frontend, Vite dev server, Zustand stores, SignalR client. |
| `SovereignEmissary` | Kotlin IntelliJ/Rider plugin. Built with Gradle (`./gradlew build`). Requires JDK 21. |

## Service Communication

- **Server** → **Librarian**: HTTP at `Librarian:BaseUrl` (default `http://archivist:5000`)
  - `POST /api/v1/retrieve` — synchronous retrieval, returns structured context
  - `POST /api/v1/intake` — asynchronous intake, returns 202, processed via background queue
- **Server** → **Weaver.Api**: HTTP at `WeaverApi:BaseUrl` (default `http://archivist:5031`)
- **Server** → **MCP Server**: HTTP at `McpServer:BaseAddress` (default `http://localhost:5150/`)
- All HttpClient calls use Polly resilience policies registered via `AddHttpResiliencePolicies()`

## Librarian API Contracts

### Synchronous Retrieval (`POST /api/v1/retrieve`)
Pipeline: embed query via TEI → query ChromaDB → synthesize via 4B librarian → rerank via RerankerService → fetch canonical entities from DB → return structured context.

### Asynchronous Intake (`POST /api/v1/intake`)
Pipeline: write Book structure to DB → return 202 → enqueue → Layer 1 rule-based check → Layer 2 LLM decision (Qwen3.5 4B) → chunk, embed via TEI, upsert to ChromaDB.

## Genesis Document Structure

The hierarchical schema for long-term memory storage in the Librarian:

```
Book → Part → Section → { Artifact (technical), Revelation (reasoning/philosophical) }
```

Short-term memory uses `SessionSummary` entities stored in per-session ChromaDB collections (`session_{sessionId}`).

## Configuration and Secrets

- `DotNetEnv.Load()` is called first in `Program.cs` — secrets come from `.env` files
- `appsettings.Development.json` is gitignored; each service has its own `appsettings.json` with defaults
- Key config sections: `LLMSettings`, `LlamaServer`, `Librarian`, `Chroma`, `TEI`, `GeminiChat`, `GeminiEmbed`
- `LLMSettings.UseLocalLLM = true` selects LlamaServerAdapter + TEI embedding provider

## LLM Adapter Pattern

All adapters implement `ILLMClient` in `SovereignWorkshop.Core`. Resolution happens at DI registration time based on `LlmSettings`:
- `UseLocalLLM = true` → `LlamaServerAdapter` (named client: `LlamaServer.Local`)
- Each adapter has a corresponding embedding generator implementing `IEmbeddingProvider`

When adding a new adapter, implement `ILLMClient` from `SovereignWorkshop.Core` following the pattern in `SovereignWorkshop.Adapters`, and wire it into the DI resolution described above.

## Frontend

- Vite proxies `/api` and `/hubs` to `http://127.0.0.1:5275` (configurable via `VITE_API_BASE_URL`)
- State management via Zustand stores in `src/store/`
- SignalR connection managed in `src/services/hub.ts`
- Build includes TypeScript type-checking: `tsc -b && vite build`

## Database

- **Server**: SQLite at `SovereignWorkshop.db`, EF Core migrations in `SovereignWorkshop.Server/Migrations/`
- **Librarian**: SQLite at `librarian.db`, EF Core migrations in `SovereignWorkshop.Librarian/Migrations/`
- Migrations are applied on startup if configured

## Testing

- Framework: xUnit + Moq
- Test project references: Core, Illuminator, Weaver.Api, Server
- Use factories in `Tests/Factories/` (e.g., `ChatHandlerFactory.CreateDefaultChatHandler`) to construct tested objects with sensible mock defaults
- Fakes in `Tests/Fakes/`: FakeAttachmentStore, FakeChromaClient, FakeEmbeddingProvider, etc.
- Shared mocks in `Tests/Helpers/SharedMocks.cs`

## Docker

Dockerfiles exist for Client (nginx), Librarian, and Illuminator. No docker-compose file is checked in — services are expected to be orchestrated externally or run locally with `dotnet run`.

## Additional Reference

For detailed architecture, model configurations, API contracts, domain entities, and active technical priorities, see `SovereignWorkshop-Architecture-Reference.md` at the repo root.
