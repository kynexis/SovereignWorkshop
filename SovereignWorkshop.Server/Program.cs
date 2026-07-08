using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Polly;
using Scalar.AspNetCore;
using SovereignWorkshop.Adapters;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Adapters.Embeddings;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Services;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Server.Clients;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Policies;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;
using SovereignWorkshop.Server.Services.LSP;
using SovereignWorkshop.Server.Services.AudioProcessing;
using TtsOptions = SovereignWorkshop.Core.Configuration.TtsOptions;
using SovereignWorkshop.Server.Services.BackgroundWorkers;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Server.Services.Terminal;
using SovereignWorkshop.Server.Services.Terminal.Commands;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Utils;
using SovereignWorkshop.Utils.Http;
using SovereignWorkshop.Weaver.Api.Services;
using BackgroundTaskQueue = SovereignWorkshop.Core.BackgroundTaskQueue;
using MEA = Microsoft.Extensions.AI;

#pragma warning disable SKEXP0010

Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Enable console logging and set minimum level to Debug for diagnostics
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Debug);

// Add selective filters so we get verbose SignalR/Kestrel logs without noise for all namespaces
// builder.Logging.AddFilter("Microsoft.AspNetCore.SignalR", LogLevel.Debug);
// builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Debug);
// builder.Logging.AddFilter("Microsoft.AspNetCore.Http.Connections", LogLevel.Debug);

builder.Services.AddHttpResiliencePolicies();

// Attachments options binding + computed instance
builder.Services.Configure<AttachmentsOptions>(builder.Configuration.GetSection("Attachments"));
builder.Services.AddSingleton(sp =>
{
    var cfg = sp.GetRequiredService<IOptions<AttachmentsOptions>>().Value;
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    if (!Path.IsPathRooted(cfg.BasePath))
    {
        cfg.BasePath = Path.Combine(env.ContentRootPath, cfg.BasePath);
    }

    try
    {
        Directory.CreateDirectory(cfg.BasePath);
    }
    catch
    {
        /* ignore */
    }

    return cfg;
});

// Controllers, Swagger, DB
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    options.JsonSerializerOptions.Converters.Add(new DateTimeUtcJsonConverter());
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddDbContext<ApplicationDbContext>(opts =>
    opts.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));

// Infrastructure: CORS, SignalR, background services, repos, stores
builder.Services.AddCors(options =>
{
    options.AddPolicy("LocalDev", policy =>
        policy.WithOrigins(
                "http://localhost:5173", "https://localhost:5173", "http://127.0.0.1:5173",
                "http://localhost:3000", "http://127.0.0.1:3000")
            .AllowAnyHeader().AllowAnyMethod().AllowCredentials());
});
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 1024 * 1024 * 20; // 20 MB
    options.HandshakeTimeout = TimeSpan.FromMinutes(5);
    options.ClientTimeoutInterval = TimeSpan.FromMinutes(10);
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.EnableDetailedErrors = false;
});

builder.Services.AddScoped<IAttachmentStore, EfAttachmentStore>();
builder.Services.AddScoped<ISessionRepository, EfSessionRepository>();
builder.Services.AddScoped<ITaskRepository, EfTaskRepository>();

builder.Services.AddSingleton<IBackgroundTaskQueue>(sp => new BackgroundTaskQueue(sp));

// Register SlotQueueManager for per-slot prioritized queues (singleton)
builder.Services.AddSingleton<ISlotQueueManager, SlotQueueManager>();

builder.Services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
    builder.Services.AddHostedService<SessionPersistenceWorker>();
    builder.Services.AddHostedService<OrphanCollectionCleanupWorker>();

// HttpClient and resilience configuration
builder.Services.AddHttpClient("GeminiResilientClient")
    .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());
builder.Services.AddTransient<VertexAuthHandler>();
builder.Services.AddHttpClient("VertexResilientClient")
    .AddHttpMessageHandler<VertexAuthHandler>()
    .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register retrieval-focused client
var librarianBase = builder.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000";
builder.Services.AddHttpClient("Librarian.Retrieve", client => { client.BaseAddress = new Uri(librarianBase); })
    // Use the general HTTP resilience policy registered by AddHttpResiliencePolicies
    .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register intake-focused client
builder.Services.AddHttpClient("Librarian.Intake", client => { client.BaseAddress = new Uri(librarianBase); })
    // Use the general HTTP resilience policy for now (you can specialize later)
    .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register Illuminator client
var illuminatorBaseUrl = builder.Configuration["Illuminator:BaseUrl"] ?? "http://localhost:5293";
builder.Services.AddHttpClient<IIlluminatorClient, IlluminatorClient>(client =>
    {
        client.BaseAddress = new Uri(illuminatorBaseUrl);
    })
    .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register Weaver client
var weaverBase = builder.Configuration["WeaverApi:BaseUrl"] ?? "http://localhost:5031/";
builder.Services.AddHttpClient<IWeaverApiClient, WeaverApiClient>(client =>
{
    client.BaseAddress = new Uri(weaverBase);
    client.Timeout = TimeSpan.FromMinutes(2);
}).AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// --- Add named LlamaServer HttpClients (Local + Archivist + Embedding) ---
var llamaServerLocalEndpoint = builder.Configuration["LlamaServer:Local:Endpoint"];
var llamaServerLibrarianEndpoint = builder.Configuration["LlamaServer:Archivist:LibrarianEndpoint"];

if (!string.IsNullOrWhiteSpace(llamaServerLocalEndpoint))
{
    builder.Services.AddHttpClient("LlamaServer.Local", client =>
    {
        client.BaseAddress = new Uri(llamaServerLocalEndpoint);
        client.Timeout =
            TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Local:TimeoutSeconds") ?? 300);
    });
}

if (!string.IsNullOrWhiteSpace(llamaServerLibrarianEndpoint))
{
    builder.Services.AddHttpClient("LlamaServer.Archivist", client =>
    {
        client.BaseAddress = new Uri(llamaServerLibrarianEndpoint);
        client.Timeout =
            TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Archivist:TimeoutSeconds") ?? 300);
    });
}

// Register TEI Embedding client (port 8082)
var teiEmbeddingEndpoint = builder.Configuration["TEI:EmbeddingEndpoint"] ?? "http://archivist:8082";
builder.Services.AddHttpClient("TEI.Embedding", client =>
{
    client.BaseAddress = new Uri(teiEmbeddingEndpoint);
    client.Timeout =
        TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("TEI:TimeoutSeconds") ?? 300);
});

// Adapter concrete registrations (Gemini, Vertex, SK) and mapping of IEmbeddingProvider
builder.Services.AddScoped<GeminiEmbeddingGenerator>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var apiKey = cfg.GetValue<string?>("GEMINI_EMBED_API_KEY") ?? cfg.GetValue<string?>("GeminiChat:EmbedApiKey");
    var model = cfg.GetValue<string?>("GeminiEmbed:Model") ?? cfg.GetValue<string?>("LLMSettings:GeminiEmbedModel");
    return new GeminiEmbeddingGenerator(httpFactory, apiKey, model);
});

var llmConfigSection = builder.Configuration.GetSection("LLMSettings");
var initialLlmSettings = llmConfigSection.Get<LlmSettings>() ?? new LlmSettings();

// Only register Vertex services if LLMSettings indicates Vertex usage.
// This prevents DI from attempting to construct Vertex adapters when no GCP config/env vars are present.
if (initialLlmSettings.UseVertexAi)
{
    builder.Services.AddScoped<VertexEmbeddingGenerator>(sp =>
    {
        var cfg = sp.GetRequiredService<IConfiguration>();
        var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
        var projectId = cfg.GetValue<string?>("GCP_PROJECT_ID") ?? cfg.GetValue<string?>("GeminiChat:GcpProjectId");
        var region = cfg.GetValue<string?>("GCP_REGION") ?? cfg.GetValue<string?>("GeminiChat:GcpRegion");
        var model = cfg.GetValue<string?>("GeminiEmbed:Model") ?? cfg.GetValue<string?>("GeminiChat:EmbedModel") ??
            cfg.GetValue<string?>("LLMSettings:LocalEmbeddingModelName") ?? "textembedding-gecko";
        var logger = sp.GetRequiredService<ILogger<VertexEmbeddingGenerator>>();

        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(region))
        {
            // Fail fast with a clearer message during startup registration rather than throwing deep in ctor later.
            throw new InvalidOperationException(
                "Vertex embedding requested (UseVertexAi=true) but GCP_PROJECT_ID or GCP_REGION is not set in configuration/environment.");
        }

        return new VertexEmbeddingGenerator(
            httpFactory,
            projectId,
            region,
            model,
            logger: logger, apiKey: null);
    });
}
else
{
    // Log a warning at startup time that Vertex was not registered due to settings.
    builder.Services.AddSingleton<object>(sp =>
    {
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
        logger.LogDebug("Vertex services not registered (UseVertexAi=false).");
        return new object(); // return a reference type; no functional purpose beyond avoiding DI errors
    });
}

// OpenAiEmbeddingGenerator
builder.Services.AddScoped<OpenAiEmbeddingGenerator>();

// TEI embedding provider (used when running local TEI as primary)
builder.Services.AddScoped<TeiEmbeddingProvider>();

// Local STT pipeline (Whisper-based, kept for potential future use)
builder.Services.AddSingleton<LocalAudioProcessor>();
builder.Services.AddSingleton<LocalSttEngine>(sp =>
{
    var modelPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ggml-small.en.bin");
    return new LocalSttEngine(modelPath);
});

// TTS pipeline (Chatterbox, remote on System B)
builder.Services.Configure<TtsOptions>(builder.Configuration.GetSection("ChatterboxTts"));
builder.Services.AddHttpClient("ChatterboxTts", client =>
{
    var ttsOpts = builder.Configuration.GetSection("ChatterboxTts").Get<TtsOptions>() ?? new TtsOptions();
    client.BaseAddress = new Uri(ttsOpts.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(ttsOpts.TimeoutSeconds);
});
builder.Services.AddSingleton<ChatterboxTtsClient>();

// Add LlamaServerChatAdapter (direct HTTP adapter) so we can target LlamaServer endpoints with explicit request-body mapping.
builder.Services.AddScoped<LlamaServerAdapter>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerAdapter>>();
    var cfg = sp.GetRequiredService<IConfiguration>();
    // Use named client "LlamaServer.Local" by default
    return new LlamaServerAdapter(httpFactory, logger, cfg);
});

// LLM client wiring: register concrete adapters earlier, return the configured one here
var llmSettings = builder.Configuration.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();
builder.Services.AddSingleton(llmSettings);

builder.Services.AddScoped<ILLMClient>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var settings = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();

    ILLMClient inner;
    if (settings.UseLocalLlm)
    {
        inner = sp.GetRequiredService<LlamaServerAdapter>();
    }
    else
    {
        throw new InvalidOperationException("No LLM provider configured.");
    }

    // Wrap with SlotQueuedLLMClient to serialize requests per-slot
    return new SlotQueuedLLMClient(inner, sp.GetRequiredService<ISlotQueueManager>(), sp.GetRequiredService<ILogger<SlotQueuedLLMClient>>());
});

// Slot state management (KV cache save/restore/reset via llama-server slot actions)
builder.Services.AddScoped<ISlotStateManager>(sp =>
{
    var adapter = sp.GetRequiredService<LlamaServerAdapter>();
    return (ISlotStateManager)adapter;
});

// Observer handler (pre-flight grounding + explorer)
builder.Services.AddScoped<IObserverHandler, ObserverHandler>();

// Checkpoint manager (file-level rollback for milestones)
builder.Services.AddSingleton<ISessionStateTracker, CheckpointManager>();

// Artificer handler (execution engine for Slot 1)
builder.Services.AddScoped<IArtificerHandler, ArtificerHandler>();

// Compiler error classifier (heuristic + LLM escalation)
builder.Services.AddSingleton<CompilerErrorClassifier>();

// Execution archiver (post-mortem packaging to Librarian)
builder.Services.AddScoped<IExecutionArchiver, ExecutionArchiver>();

// register IEmbeddingProvider to point to the concrete adapter chosen by LLMSettings.
// This is required because OpenAiEmbeddingGenerator depends on IEmbeddingProvider.
builder.Services.AddScoped<IEmbeddingProvider>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var settings = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();

    if (settings.UseLocalLlm)
    {
        // When using local inference, use TEI embedding provider.
        return sp.GetRequiredService<TeiEmbeddingProvider>();
    }

    if (settings.UseVertexAi)
    {
        // return sp.GetRequiredService<VertexClientAdapter>();
    }

    if (settings.UseGemini)
    {
        // return sp.GetRequiredService<GeminiClientAdapter>();
    }

    // If nothing configured, prefer a failing explicit message rather than returning OpenAiEmbeddingGenerator
    // which would create a dependency loop.
    throw new InvalidOperationException(
        "No embedding provider configured for IEmbeddingProvider. Set UseVertexAI/UseGemini/UseLocalLLM in LLMSettings.");
});

// When using local LLMs we do not configure Semantic Kernel connectors (OpenAI) to avoid
// mixing transport layers. If you still need SK for orchestration/plugins, configure Kernel
// explicitly elsewhere and ensure it does not register transport connectors for the local LLM.
// For now we only register Kernel when non-local providers require it (e.g., Gemini).
builder.Services.AddSingleton<Kernel>(_ =>
{
    var kernelBuilder = Kernel.CreateBuilder();

    // TODO: Remove Semantic Kernel dependencies.
    // if (currentLlmSettings.UseGemini)
    // {
    //     kernelBuilder.AddGoogleAIGeminiChatCompletion(currentLlmSettings.GeminiModelName ?? "gemini-2.5-flash",
    //         currentLlmSettings.GeminiApiKey ?? string.Empty);
    // }

    // Only build/import plugins; avoid registering OpenAI/embedding connectors for local LLM.
    var kernel = kernelBuilder.Build();
    return kernel;
});

// Register KernelEmbeddingGenerator (wraps kernel-registered embedding generator)
builder.Services.AddScoped<KernelEmbeddingGenerator>();

// Single authoritative MEA.IEmbeddingGenerator<> mapping (no duplicates).
builder.Services.AddScoped<MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var llmConfig = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();

    // If using kernel-backed LLM locally, prefer the KernelEmbeddingGenerator adapter (it delegates into Kernel's registered MEA generator).
    if (llmConfig.UseLocalLlm)
    {
        // We intentionally avoid using SK connectors for local LLMs; if callers require MEA compatibility,
        // they can still use OpenAiEmbeddingGenerator which delegates to IEmbeddingProvider (now backed by LlamaServerEmbeddingProvider).
        return sp.GetRequiredService<KernelEmbeddingGenerator>();
    }

    // Cloud/backed providers
    if (llmConfig.UseVertexAi)
    {
        return sp.GetRequiredService<VertexEmbeddingGenerator>();
    }

    if (llmConfig.UseGemini)
    {
        return sp.GetRequiredService<GeminiEmbeddingGenerator>();
    }

    // Default: fallback to OpenAI-compatible generator (only used when local kernel not selected)
    return sp.GetRequiredService<OpenAiEmbeddingGenerator>();
});

builder.Services.AddScoped<TokenCountingClient>();

// Register ITokenCountingClient so it maps to the concrete adapter chosen by LLMSettings.
// If using a local LLM (LlamaServer), we prefer using the ILLMClient's CountTokensForMessagesAsync instead of adapter-specific counting.
builder.Services.AddScoped<ITokenCountingClient>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var settings = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();

    if (settings.UseLocalLlm)
    {
        // Local LLM: LlamaServerAdapter can provide vendor-specific counts or you can rely on ILLMClient responses.
        // If your LlamaServerAdapter doesn't implement ITokenCountingClient, return a simple helper that delegates to ILLMClient.
        var llm = sp.GetRequiredService<ILLMClient>();
        if (llm is ITokenCountingClient llmAsTokenCounter) return llmAsTokenCounter;

        // Fallback: return a TokenCountingClient helper (stateless, uses reflection fallback).
        return sp.GetRequiredService<TokenCountingClient>();
    }

    // For cloud providers prefer their adapters which implement ITokenCountingClient
    // if (settings.UseVertexAi) return sp.GetRequiredService<VertexClientAdapter>();
    // if (settings.UseGemini) return sp.GetRequiredService<GeminiClientAdapter>();

    // Default fallback: TokenCountingClient approximation
    return sp.GetRequiredService<TokenCountingClient>();
});

builder.Services.AddScoped<ChatRequestHandler>(sp =>
{
    var chatClient = sp.GetRequiredService<ILLMClient>();
    var logger = sp.GetRequiredService<ILogger<ChatRequestHandler>>();
    var sessionRepo = sp.GetRequiredService<ISessionRepository>();
    var hub = sp.GetRequiredService<IHubContext<ChatHub>>();
    var attachOpts = sp.GetRequiredService<AttachmentsOptions>();
    var bgQueue = sp.GetRequiredService<IBackgroundTaskQueue>();
    var db = sp.GetRequiredService<ApplicationDbContext>();
    var serviceProvider = sp.GetRequiredService<IServiceProvider>();
    var diagnosticsService = sp.GetRequiredService<IDiagnosticsService>();
    var attachmentProcessor = sp.GetRequiredService<IAttachmentProcessor>();
    var toolRegistryService = sp.GetRequiredService<IToolRegistryService>();
    var settings = sp.GetRequiredService<LlmSettings>();
    var focusChainEngine = sp.GetRequiredService<FocusChainEngine>();
    var commandRouter = sp.GetRequiredService<ICommandRouter>();
    var agenticExecutor = sp.GetRequiredService<AgenticExecutor>();
    var ttsClient = sp.GetService<ChatterboxTtsClient>();
    var ttsOptions = sp.GetRequiredService<IOptions<TtsOptions>>().Value;

    return new ChatRequestHandler(
        chatClient, logger, sessionRepo, hub, attachOpts,
        bgQueue, db, serviceProvider, diagnosticsService,
        attachmentProcessor, toolRegistryService, settings,
        focusChainEngine, commandRouter, agenticExecutor,
        ttsClient, ttsOptions);
});

builder.Services.AddScoped<IAttachmentProcessor, AttachmentProcessor>();

builder.Services.AddScoped<ILibrarianClient, LibrarianClient>();

builder.Services.AddToolExecutionPolicies(opts =>
{
    opts.Timeout = TimeSpan.FromSeconds(20);
    opts.RetryCount = 1;
    opts.BulkheadMaxParallelization = 4;
    opts.BulkheadMaxQueuingActions = 8;
    opts.CircuitExceptionsAllowedBeforeBreaking = 3;
    opts.CircuitDuration = TimeSpan.FromSeconds(30);
});

builder.Services.AddSingleton<IMcpService, McpService>(); 
builder.Services.AddScoped<AgenticExecutor>();
builder.Services.AddScoped<MarkdownPlanManager>();
builder.Services.AddScoped<FocusChainEngine>();
builder.Services.AddScoped<ICommitPlanHandler, CommitPlanHandler>();
builder.Services.AddScoped<GenerateCommitMessageService>();
builder.Services.AddSingleton<IQuestionService, QuestionService>();

// Command handlers
builder.Services.AddScoped<ICommandHandler, DraftPlanCommandHandler>();
builder.Services.AddScoped<ICommandHandler, CommitPlanCommandHandler>();
builder.Services.AddScoped<ICommandHandler, ExecutePlanCommandHandler>();
builder.Services.AddScoped<ICommandHandler, UndoCommandHandler>();
builder.Services.AddScoped<ICommandHandler, ArchiveExecutionCommandHandler>();
builder.Services.AddScoped<ICommandHandler, ResumeExecutionCommandHandler>();
builder.Services.AddScoped<ICommandHandler, RestoreStrategistCommandHandler>();
builder.Services.AddScoped<ICommandHandler, CacheCommandHandler>();
builder.Services.AddScoped<ICommandHandler, HelpCommandHandler>();
builder.Services.AddScoped<ICommandHandler, StatusCommandHandler>();
builder.Services.AddScoped<ICommandHandler, RedoCommandHandler>();
builder.Services.AddScoped<ICommandHandler, ClearCommandHandler>();
builder.Services.AddScoped<ICommandHandler, SkipCommandHandler>();
builder.Services.AddScoped<ICommandHandler, ObserverCommandHandler>();
builder.Services.AddScoped<ICommandRouter, CommandRouter>();

// Terminal services
  builder.Services.AddSingleton<TerminalWriteBuffer>(sp =>
    {
        var logger = sp.GetRequiredService<ILogger<TerminalWriteBuffer>>();
        var hubContext = sp.GetRequiredService<IHubContext<TerminalHub>>();
        Func<string, string, Task> flush = async (connectionId, text) =>
        {
            try
            {
                await hubContext.Clients.Client(connectionId).SendAsync("terminalWrite", text).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to flush terminal write to {ConnectionId}", connectionId);
            }
        };
        return new TerminalWriteBuffer(flush, logger);
    });
builder.Services.AddScoped<TabCompletionService>();

builder.Services.AddSingleton<IToolRegistryService>(sp =>
{
    var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var logger = sp.GetRequiredService<ILogger<ToolRegistryService>>();
    return new ToolRegistryService(scopeFactory, logger);
});

// File watcher for editor sync
builder.Services.AddSingleton<WorkspaceFileWatcherService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkspaceFileWatcherService>());

// Git service
builder.Services.AddSingleton<GitService>();

builder.Services.Configure<ScalarOptions>(options =>
{
    options.Title = builder.Configuration["Scalar:Title"] ?? "Sovereign Workshop API";
});

var app = builder.Build();

  // Initialize the ToolRegistryService
using (var scope = app.Services.CreateScope())
{
    var toolRegistry = scope.ServiceProvider.GetRequiredService<IToolRegistryService>();
    await toolRegistry.InitializeAsync();
}

// Short redirect endpoints
app.MapGet("/", ctx =>
{
    ctx.Response.Redirect("/scalar/", permanent: false);
    return Task.CompletedTask;
});
app.MapGet("/swagger", ctx =>
{
    ctx.Response.Redirect("/scalar/", permanent: false);
    return Task.CompletedTask;
});

// Pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.MapScalarApiReference(options =>
        options.AddDocument("v1", "SovereignWorkshop API", "/swagger/v1/swagger.json"));
}

app.UseHttpsRedirection();
app.UseCors("LocalDev");
app.UseWebSockets();

// LSP WebSocket bridge — multi-language dispatch, forwards browser WebSocket frames to LSP stdio processes
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value;
    if (path != null && path.StartsWith("/lsp/", StringComparison.OrdinalIgnoreCase))
    {
        if (context.WebSockets.IsWebSocketRequest)
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2)
            {
                var language = segments[1].ToLower();

                string executable;
                string[] args;

                switch (language)
                {
                    case "csharp":
                        executable = "csharp-ls";
                        args = Array.Empty<string>();
                        break;
                    case "typescript":
                    case "javascript":
                        executable = "typescript-language-server";
                        args = new[] { "--stdio" };
                        break;
                    case "json":
                        executable = "vscode-json-language-server";
                        args = new[] { "--stdio" };
                        break;
                    case "html":
                        executable = "vscode-html-language-server";
                        args = new[] { "--stdio" };
                        break;
                    case "css":
                        executable = "vscode-css-language-server";
                        args = new[] { "--stdio" };
                        break;
                    default:
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return;
                }

                var cfg = context.RequestServices.GetRequiredService<IConfiguration>();
                var workspaceRoot = context.Request.Query["workspace"].ToString()
                    ?? cfg["WorkspaceRoot"]
                    ?? Directory.GetCurrentDirectory();

                using var webSocket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);

                var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();
                var logger = loggerFactory.CreateLogger<LspWebSocketBridge>();

                await using var bridge = new LspWebSocketBridge(
                    logger,
                    webSocket,
                    executable,
                    args,
                    workspaceRoot
                );

                await bridge.StartAsync(context.RequestAborted).ConfigureAwait(false);

                await Task.WhenAny(
                    bridge.CompletionTask,
                    Task.Delay(Timeout.Infinite, context.RequestAborted)
                ).ConfigureAwait(false);

                return;
            }
        }
    }
    await next().ConfigureAwait(false);
});

// Startup probe: non-blocking attempt to contact external Librarian health endpoint and log result.
_ = Task.Run(async () =>
{
    try
    {
        using var scope = app.Services.CreateScope();
        var librarianClient = scope.ServiceProvider.GetService<ILibrarianClient>();
        if (librarianClient != null)
        {
            try
            {
                var resp = await librarianClient.HealthCheckAsync(CancellationToken.None).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    app.Logger.LogInformation("Startup probe: Librarian reachable at {BaseUrl}",
                        app.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000");
                }
                else
                {
                    app.Logger.LogWarning("Startup probe: Librarian health check returned {StatusCode}",
                        resp.StatusCode);
                }
            }
            catch (Exception ex)
            {
                app.Logger.LogWarning(ex, "Startup probe: failed to call Librarian health endpoint.");
            }
        }
        else
        {
            app.Logger.LogInformation(
                "Startup probe: ILibrarianClient not registered; skipping Librarian health check.");
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Startup probe: unexpected error while probing Librarian.");
    }
});

// Static files for attachments if configured
var attachOpts = app.Services.GetService<AttachmentsOptions>();
if (attachOpts != null && attachOpts.ServeFilesFromStatic && Directory.Exists(attachOpts.BasePath))
{
    var fileProvider = new PhysicalFileProvider(attachOpts.BasePath);
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider, RequestPath = "/Attachments" });
}

app.MapControllers().RequireCors("LocalDev");
app.MapHub<ChatHub>("/hubs/chat").RequireCors("LocalDev");
app.MapHub<TerminalHub>("/hubs/terminal").RequireCors("LocalDev");
app.MapHub<EditorHub>("/hubs/editor").RequireCors("LocalDev");

app.Run();