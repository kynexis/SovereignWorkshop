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
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Models.Config;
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
using SovereignWorkshop.Server.Services.Commands;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Utils;
using SovereignWorkshop.Utils.Http;
using SovereignWorkshop.Weaver.Api.Services;
using BackgroundTaskQueue = SovereignWorkshop.Core.BackgroundTaskQueue;

Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Enable console logging and set minimum level to Debug for diagnostics
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Debug);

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
{
    var connStr = builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=SovereignWorkshop.db";
    // Default Timeout prevents instant "database is locked" failures; WAL mode is set via PRAGMA on startup.
    var effectiveConnStr = connStr + (connStr.Contains("Default Timeout") ? "" : ";Default Timeout=5");
    opts.UseSqlite(effectiveConnStr);
});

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
    options.MaximumReceiveMessageSize = 1024 * 1024 * 20;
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

// RAG feature toggle
var ragEnabled = builder.Configuration.GetValue<bool?>("RAG:Enabled") ?? true;

if (ragEnabled)
{
    builder.Services.AddHostedService<OrphanCollectionCleanupWorker>();

    // Register retrieval-focused client
    var librarianBase = builder.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000";
    builder.Services.AddHttpClient("Librarian.Retrieve", client => { client.BaseAddress = new Uri(librarianBase); })
        .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

    // Register intake-focused client
    builder.Services.AddHttpClient("Librarian.Intake", client => { client.BaseAddress = new Uri(librarianBase); })
        .AddPolicyHandler((sp, _) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());
}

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

// Add LlamaServerChatAdapter (direct HTTP adapter)
builder.Services.AddScoped<LlamaServerAdapter>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerAdapter>>();
    var cfg = sp.GetRequiredService<IConfiguration>();
    return new LlamaServerAdapter(httpFactory, logger, cfg);
});

// LLM client wiring
builder.Services.AddScoped<ILLMClient>(sp =>
{
    var inner = sp.GetRequiredService<LlamaServerAdapter>();
    return new SlotQueuedLLMClient(inner, sp.GetRequiredService<ISlotQueueManager>(), sp.GetRequiredService<ILogger<SlotQueuedLLMClient>>());
});

// Slot state management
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
if (ragEnabled)
{
    builder.Services.AddScoped<IExecutionArchiver, ExecutionArchiver>();
}

// register IEmbeddingProvider
builder.Services.AddScoped<IEmbeddingProvider>(sp =>
    sp.GetRequiredService<TeiEmbeddingProvider>());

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
    var focusChainEngine = sp.GetRequiredService<FocusChainEngine>();
    var commandRouter = sp.GetRequiredService<ICommandRouter>();
    var agenticExecutor = sp.GetRequiredService<AgenticExecutor>();
    var ttsClient = sp.GetService<ChatterboxTtsClient>();
    var ttsOptions = sp.GetRequiredService<IOptions<TtsOptions>>().Value;
    var tzSettings = sp.GetRequiredService<IOptions<UserTimezoneSettings>>();
    var config = sp.GetRequiredService<IConfiguration>();

    var ragSettings = sp.GetRequiredService<IOptions<RagSettings>>();
    return new ChatRequestHandler(
        chatClient, logger, sessionRepo, hub, attachOpts,
        bgQueue, db, serviceProvider, diagnosticsService,
        attachmentProcessor, toolRegistryService,
        focusChainEngine, commandRouter, agenticExecutor,
        config, tzSettings, ragSettings, ttsClient, ttsOptions);
});

builder.Services.AddScoped<IAttachmentProcessor, AttachmentProcessor>();

if (ragEnabled)
{
    builder.Services.AddScoped<ILibrarianClient, LibrarianClient>();
}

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

// Context pruning for in-loop compaction during agentic execution
builder.Services.Configure<SelectivePrunerOptions>(builder.Configuration.GetSection("ContextPruner"));
builder.Services.Configure<RagSettings>(builder.Configuration.GetSection("RAG"));
builder.Services.Configure<UserTimezoneSettings>(builder.Configuration.GetSection("UserTimeZone"));
builder.Services.AddScoped<IContextPruner, SelectivePruner>();
builder.Services.AddScoped<IContextCompactor, LLMContextCompactor>();

builder.Services.AddScoped<AgenticExecutor>(sp =>
{
    var llmClient = sp.GetRequiredService<ILLMClient>();
    var mcpService = sp.GetRequiredService<IMcpService>();
    var logger = sp.GetRequiredService<ILogger<AgenticExecutor>>();
    var contextPruner = sp.GetService<IContextPruner>();
    var contextCompactor = sp.GetService<IContextCompactor>();
    var sessionRepo = sp.GetService<ISessionRepository>();
    var prunerOptions = sp.GetRequiredService<IOptions<SelectivePrunerOptions>>();
    return new AgenticExecutor(llmClient, mcpService, logger, contextPruner, contextCompactor, sessionRepo, prunerOptions);
});
builder.Services.AddScoped<MarkdownPlanManager>(sp =>
    new MarkdownPlanManager(
        sp.GetRequiredService<ILogger<MarkdownPlanManager>>(),
        Directory.GetCurrentDirectory()));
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
builder.Services.AddScoped<ICommandHandler, CompactCommandHandler>();
builder.Services.AddScoped<ICommandRouter, CommandRouter>();

// Terminal services (PTY shell)
builder.Services.AddScoped<TabCompletionService>(); // Currently unused
builder.Services.AddSingleton<string>(sp => sp.GetRequiredService<IConfiguration>().GetValue<string>("WorkspaceRoot") ?? Directory.GetCurrentDirectory());
builder.Services.AddSingleton<TerminalSessionManager>();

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

    // Enable WAL journal mode for concurrent read/write support
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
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

// LSP WebSocket bridge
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

// Startup probe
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

// Terminal hub (PTY shell) — conditional registration
var terminalEnabled = builder.Configuration.GetValue<bool?>("Terminal:Enabled") ?? true;
if (terminalEnabled)
{
    var currentUsername = System.Environment.UserName;
    var isRoot = currentUsername.Equals("root", StringComparison.OrdinalIgnoreCase)
        || (System.OperatingSystem.IsLinux() && System.Environment.GetEnvironmentVariable("SUDO_USER") == null && currentUsername == "root");
    if (isRoot)
    {
        Console.WriteLine("\n[SECURITY WARNING] Terminal hub is enabled while running as root.");
        Console.WriteLine("Any user with access to the terminal WebSocket gets a root shell.");
        Console.WriteLine("Consider running the server as a non-root user or set Terminal:Enabled to false.\n");
    }
    app.MapHub<TerminalHub>("/hubs/terminal").RequireCors("LocalDev");
}
else
{
    app.Logger.LogWarning("Terminal hub is disabled by configuration (Terminal:Enabled = false).");
}
app.MapHub<EditorHub>("/hubs/editor").RequireCors("LocalDev");

app.Run();
