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
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Server.Clients;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Policies;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.BackgroundWorkers;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Utils;
using SovereignWorkshop.Utils.Http;
using SovereignWorkshop.Weaver.Api.Interfaces;
using SovereignWorkshop.Weaver.Api.Services;
using BackgroundTaskQueue = SovereignWorkshop.Librarian.Services.BackgroundTaskQueue;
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

builder.Services.AddSingleton<WorkshopModeService>();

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

builder.Services.AddScoped<IMessageRepository, EfMessageRepository>();
builder.Services.AddScoped<IAttachmentStore, EfAttachmentStore>();
builder.Services.AddScoped<ISessionRepository, EfSessionRepository>();

builder.Services.AddSingleton<IBackgroundTaskQueue>(sp => new BackgroundTaskQueue(sp));

// Register SlotQueueManager for per-slot prioritized queues (singleton)
builder.Services.AddSingleton<ISlotQueueManager, SlotQueueManager>();

builder.Services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
builder.Services.AddHostedService<SessionPersistenceWorker>();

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

// Register MCP service client
var mcpBaseUrl = builder.Configuration["McpServer:BaseAddress"] ?? "http://localhost:5150/";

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
var llamaServerEmbeddingEndpoint = builder.Configuration["LlamaServer:Archivist:EmbeddingEndpoint"];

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

if (!string.IsNullOrWhiteSpace(llamaServerEmbeddingEndpoint))
{
    builder.Services.AddHttpClient("LlamaServer.Embedding", client =>
    {
        client.BaseAddress = new Uri(llamaServerEmbeddingEndpoint);
        client.Timeout =
            TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Embedding:TimeoutSeconds") ?? 300);
    });
}

builder.Services.AddHttpClient("McpServer", (sp, client) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var baseAddr = cfg["McpServer:BaseAddress"] ?? "http://localhost:5150/";
    client.BaseAddress = new Uri(baseAddr);
    client.Timeout = TimeSpan.FromSeconds(30);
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

    // Vertex adapter
    builder.Services.AddScoped<VertexClientAdapter>(sp =>
    {
        var cfg = sp.GetRequiredService<IConfiguration>();
        var logger = sp.GetRequiredService<ILogger<VertexClientAdapter>>();
        var projectId = cfg.GetValue<string?>("GeminiChat:GcpProjectId") ?? cfg.GetValue<string?>("GCP_PROJECT_ID");
        var region = cfg.GetValue<string?>("GeminiChat:GcpRegion") ?? cfg.GetValue<string?>("GCP_REGION");
        var model = cfg.GetValue<string?>("GeminiChat:Model");
        var mainHttpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
        var resilientFactory = new ResilientHttpClientFactory(mainHttpClientFactory, "VertexResilientClient");
        var vertexEmbeddingGenerator = sp.GetRequiredService<VertexEmbeddingGenerator>();
        var attachmentStoreV = sp.GetRequiredService<IAttachmentStore>();
        var attachOptsV = sp.GetRequiredService<AttachmentsOptions>();

        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(region))
        {
            // Defensive: avoid constructing adapter with missing essential configuration.
            throw new InvalidOperationException(
                "Vertex client requested (UseVertexAi=true) but GCP_PROJECT_ID or GCP_REGION is not set in configuration/environment.");
        }

        return new VertexClientAdapter(projectId, region, model, logger, resilientFactory, vertexEmbeddingGenerator,
            attachmentStoreV, attachOptsV);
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

// LlamaServer embedding provider (used when running local LlamaServer as primary)
builder.Services.AddScoped<LlamaServerEmbeddingProvider>();

// Gemini adapter
builder.Services.AddScoped<GeminiClientAdapter>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var logger = sp.GetRequiredService<ILogger<GeminiClientAdapter>>();
    var apiKey = cfg.GetValue<string?>("GeminiChat:ApiKey");
    var model = cfg.GetValue<string?>("GeminiChat:Model");
    var mainHttpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
    var resilientFactory = new ResilientHttpClientFactory(mainHttpClientFactory, "GeminiResilientClient");
    var geminiEmbeddingGenerator = sp.GetRequiredService<GeminiEmbeddingGenerator>();
    var attachmentStore = sp.GetRequiredService<IAttachmentStore>();
    var attachOpts = sp.GetRequiredService<AttachmentsOptions>();
    return new GeminiClientAdapter(apiKey, model, logger, resilientFactory, geminiEmbeddingGenerator, attachmentStore,
        attachOpts);
});

// SK adapter (kernel/local)
builder.Services.AddScoped<KernelClientAdapter>();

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
    if (settings.UseLocalLlm) return sp.GetRequiredService<LlamaServerAdapter>();
    if (settings.UseVertexAi) return sp.GetRequiredService<VertexClientAdapter>();
    if (settings.UseGemini) return sp.GetRequiredService<GeminiClientAdapter>();
    throw new InvalidOperationException("No LLM provider configured.");
});

// register IEmbeddingProvider to point to the concrete adapter chosen by LLMSettings.
// This is required because OpenAiEmbeddingGenerator depends on IEmbeddingProvider.
builder.Services.AddScoped<IEmbeddingProvider>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var settings = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();

    if (settings.UseLocalLlm)
    {
        // When using a local LlamaServer, prefer the direct LlamaServerEmbeddingProvider (no Semantic Kernel).
        return sp.GetRequiredService<LlamaServerEmbeddingProvider>();
    }

    if (settings.UseVertexAi)
    {
        return sp.GetRequiredService<VertexClientAdapter>();
    }

    if (settings.UseGemini)
    {
        return sp.GetRequiredService<GeminiClientAdapter>();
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
    if (settings.UseVertexAi) return sp.GetRequiredService<VertexClientAdapter>();
    if (settings.UseGemini) return sp.GetRequiredService<GeminiClientAdapter>();

    // Default fallback: TokenCountingClient approximation
    return sp.GetRequiredService<TokenCountingClient>();
});

// Register a local adapter implementation as IContextWeaver that delegates to the remote Weaver API.
// This adapter is lightweight and only depends on IWeaverApiClient + ILogger, so it avoids pulling in full Weaver-host dependencies.
builder.Services.AddScoped<IContextWeaver, ContextWeaverAdapter>();
builder.Services.AddScoped<IContextSynthesizer, ContextSynthesizerAdapter>();
builder.Services.AddScoped<ISessionSummarizer, SessionSummarizer>();

builder.Services.AddScoped<ChatRequestHandler>(sp =>
{
    var chatClient = sp.GetRequiredService<ILLMClient>();
    var logger = sp.GetRequiredService<ILogger<ChatRequestHandler>>();
    var sessionRepo = sp.GetRequiredService<ISessionRepository>();
    var hub = sp.GetRequiredService<IHubContext<ChatHub>>();
    var attachmentStore = sp.GetRequiredService<IAttachmentStore>();
    var attachOpts = sp.GetRequiredService<AttachmentsOptions>();
    var bgQueue = sp.GetRequiredService<IBackgroundTaskQueue>();
    var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var db = sp.GetRequiredService<ApplicationDbContext>();
    var serviceProvider = sp.GetRequiredService<IServiceProvider>();
    var contextWeaver = sp.GetRequiredService<IContextWeaver>();
    var contextSynthesizer = sp.GetRequiredService<IContextSynthesizer>();
    var diagnosticsService = sp.GetRequiredService<IDiagnosticsService>();
    var attachmentProcessor = sp.GetRequiredService<IAttachmentProcessor>();
    var mcpService = sp.GetRequiredService<IMcpService>();
    var toolRegistryService = sp.GetRequiredService<ToolRegistryService>();
    var sessionSummarizer = sp.GetRequiredService<ISessionSummarizer>();
    var settings = sp.GetRequiredService<LlmSettings>();
    var librarianClient = sp.GetService<ILibrarianClient>();
    var weaverApiClient = sp.GetService<IWeaverApiClient>();
    var modeService = sp.GetService<WorkshopModeService>();

    return new ChatRequestHandler(
        chatClient, logger, sessionRepo, hub, attachmentStore, attachOpts,
        bgQueue, scopeFactory, db, serviceProvider, contextWeaver, contextSynthesizer,
        diagnosticsService, attachmentProcessor, mcpService, toolRegistryService, sessionSummarizer,
        settings, librarianClient, weaverApiClient, modeService);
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

builder.Services.AddScoped<IMcpService, McpService>();
builder.Services.AddSingleton<ToolRegistryService>(sp =>
{
    var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var logger = sp.GetRequiredService<ILogger<ToolRegistryService>>();
    return new ToolRegistryService(scopeFactory, logger);
});

builder.Services.Configure<ScalarOptions>(options =>
{
    options.Title = builder.Configuration["Scalar:Title"] ?? "Sovereign Workshop API";
});

var app = builder.Build();

// Initialize the ToolRegistryService
using (var scope = app.Services.CreateScope())
{
    var toolRegistry = scope.ServiceProvider.GetRequiredService<ToolRegistryService>();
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

app.Run();