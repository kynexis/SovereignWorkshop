using System.ClientModel;
using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Polly;
using Scalar.AspNetCore;
using SovereignWorkshop.Adapters.Adapters;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshop.Weaver.Services;
using SovereignWorkshop.Server.Clients;
using SovereignWorkshop.Server.Configuration;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Policies;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.BackgroundWorkers;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Server.Utils;
using BackgroundTaskQueue = SovereignWorkshop.Server.Utils.BackgroundTaskQueue;
using MEA = Microsoft.Extensions.AI;

#pragma warning disable SKEXP0010

Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Enable console logging and set minimum level to Debug for diagnostics
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Debug);

// Add selective filters so we get verbose SignalR/Kestrel logs without noise for all namespaces
builder.Logging.AddFilter("Microsoft.AspNetCore.SignalR", LogLevel.Debug);
builder.Logging.AddFilter("Microsoft.AspNetCore.Http.Connections", LogLevel.Debug);
// builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Debug);

builder.Services.AddSingleton<ModeService>();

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
    try { Directory.CreateDirectory(cfg.BasePath); } catch { /* ignore */ }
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
builder.Services.AddScoped<IArchiveStore, EfArchiveStore>();

builder.Services.AddSingleton<IBackgroundTaskQueue>(sp => new BackgroundTaskQueue(sp));
builder.Services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
builder.Services.AddHostedService<SessionPersistenceWorker>();

// HttpClient and resilience configuration
builder.Services.AddHttpClient("GeminiResilientClient")
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());
builder.Services.AddTransient<VertexAuthHandler>();
builder.Services.AddHttpClient("VertexResilientClient")
    .AddHttpMessageHandler<VertexAuthHandler>()
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register retrieval-focused client
var librarianBase = builder.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000";
builder.Services.AddHttpClient("Librarian.Retrieve", client =>
    {
        client.BaseAddress = new Uri(librarianBase);
    })
    // Use the general HTTP resilience policy registered by AddHttpResiliencePolicies
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register intake-focused client
builder.Services.AddHttpClient("Librarian.Intake", client =>
    {
        client.BaseAddress = new Uri(librarianBase);
    })
    // Use the general HTTP resilience policy for now (you can specialize later)
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register Illuminator client
var illuminatorBaseUrl = builder.Configuration["Illuminator:BaseUrl"] ?? "http://localhost:5293";
builder.Services.AddHttpClient<IIlluminatorClient, IlluminatorClient>(client =>
    {
        client.BaseAddress = new Uri(illuminatorBaseUrl);
    })
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// --- Add named LlamaServer HttpClients (Local + Archivist + Embedding) ---
var llamaServerLocalEndpoint = builder.Configuration["LlamaServer:Local:Endpoint"];
var llamaServerLibrarianEndpoint = builder.Configuration["LlamaServer:Archivist:LibrarianEndpoint"];
var llamaServerEmbeddingEndpoint = builder.Configuration["LlamaServer:Archivist:EmbeddingEndpoint"];

if (!string.IsNullOrWhiteSpace(llamaServerLocalEndpoint))
{
    builder.Services.AddHttpClient("LlamaServer.Local", client =>
    {
        client.BaseAddress = new Uri(llamaServerLocalEndpoint);
        client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Local:TimeoutSeconds") ?? 300);
    });
}

if (!string.IsNullOrWhiteSpace(llamaServerLibrarianEndpoint))
{
    builder.Services.AddHttpClient("LlamaServer.Archivist", client =>
    {
        client.BaseAddress = new Uri(llamaServerLibrarianEndpoint);
        client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Archivist:TimeoutSeconds") ?? 300);
    });
}

if (!string.IsNullOrWhiteSpace(llamaServerEmbeddingEndpoint))
{
    builder.Services.AddHttpClient("LlamaServer.Embedding", client =>
    {
        client.BaseAddress = new Uri(llamaServerEmbeddingEndpoint);
        client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Embedding:TimeoutSeconds") ?? 300);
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

builder.Services.AddScoped<VertexEmbeddingGenerator>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var projectId = cfg.GetValue<string?>("GCP_PROJECT_ID") ?? cfg.GetValue<string?>("GeminiChat:GcpProjectId");
    var region = cfg.GetValue<string?>("GCP_REGION") ?? cfg.GetValue<string?>("GeminiChat:GcpRegion");
    var model = cfg.GetValue<string?>("GeminiEmbed:Model") ?? cfg.GetValue<string?>("GeminiChat:EmbedModel") ?? cfg.GetValue<string?>("LLMSettings:LocalEmbeddingModelName") ?? "textembedding-gecko";
    var logger = sp.GetRequiredService<ILogger<VertexEmbeddingGenerator>>();
    return new VertexEmbeddingGenerator(
        httpFactory,
        projectId ?? throw new InvalidOperationException("GCP_PROJECT_ID is required for Vertex embedding generator."),
        region ?? throw new InvalidOperationException("GCP_REGION is required for Vertex embedding generator."),
        model,
        logger: logger, apiKey: null);
});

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
    return new GeminiClientAdapter(apiKey, model, logger, resilientFactory, geminiEmbeddingGenerator, attachmentStore, attachOpts);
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
    return new VertexClientAdapter(projectId, region, model, logger, resilientFactory, vertexEmbeddingGenerator, attachmentStoreV, attachOptsV);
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
    return new LlamaServerAdapter(httpFactory, logger, cfg, "LlamaServer.Local");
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
    throw new InvalidOperationException("No embedding provider configured for IEmbeddingProvider. Set UseVertexAI/UseGemini/UseLocalLLM in LLMSettings.");
});

// When using local LLMs we do not configure Semantic Kernel connectors (OpenAI) to avoid
// mixing transport layers. If you still need SK for orchestration/plugins, configure Kernel
// explicitly elsewhere and ensure it does not register transport connectors for the local LLM.
// For now we only register Kernel when non-local providers require it (e.g., Gemini).
builder.Services.AddSingleton<Kernel>(sp =>
{
    var currentLlmSettings = sp.GetRequiredService<LlmSettings>();
    var cfg = sp.GetRequiredService<IConfiguration>();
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
    var llmSettings = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();

    // If using kernel-backed LLM locally, prefer the KernelEmbeddingGenerator adapter (it delegates into Kernel's registered MEA generator).
    if (llmSettings.UseLocalLlm)
    {
        // We intentionally avoid using SK connectors for local LLMs; if callers require MEA compatibility,
        // they can still use OpenAiEmbeddingGenerator which delegates to IEmbeddingProvider (now backed by LlamaServerEmbeddingProvider).
        return sp.GetRequiredService<KernelEmbeddingGenerator>();
    }

    // Cloud/backed providers
    if (llmSettings.UseVertexAi)
    {
        return sp.GetRequiredService<VertexEmbeddingGenerator>();
    }

    if (llmSettings.UseGemini)
    {
        return sp.GetRequiredService<GeminiEmbeddingGenerator>();
    }

    // Default: fallback to OpenAI-compatible generator (only used when local kernel not selected)
    return sp.GetRequiredService<OpenAiEmbeddingGenerator>();
});

// Token counting, codex, summarizer, synthesizer, weaver, attachments, MCP service, policies, memory
builder.Services.AddScoped<ITokenCountingClient>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var settings = cfg.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();
    return settings.UseVertexAi ? sp.GetRequiredService<VertexClientAdapter>() : sp.GetRequiredService<GeminiClientAdapter>();
});

// TODO: Replace with Librarian
// builder.Services.AddScoped<ICodexService, CodexService>();
builder.Services.AddScoped<ISummarizer>(sp =>
{
    var tokenCounter = sp.GetRequiredService<ITokenCountingClient>();
    var llmClient = sp.GetRequiredService<ILLMClient>();
    var logger = sp.GetRequiredService<ILogger<WeaverSummarizer>>();
    var configuration = sp.GetRequiredService<IConfiguration>();
    return new WeaverSummarizer(tokenCounter, llmClient, logger, configuration);
});

builder.Services.AddScoped<ISessionSummarizer>(sp =>
{
    var tokenCounter = sp.GetService<ITokenCountingClient>();
    var llmClient = sp.GetRequiredService<ILLMClient>();
    var logger = sp.GetRequiredService<ILogger<SessionSummarizer>>();
    var configuration = sp.GetRequiredService<IConfiguration>();
    return new SessionSummarizer(tokenCounter, llmClient, logger, configuration);
});

builder.Services.AddScoped<IContextSynthesizer, ContextSynthesizer>();
builder.Services.AddScoped<IContextWeaver>(sp =>
{
    // var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var summarizer = sp.GetRequiredService<ISummarizer>();
    var logger = sp.GetRequiredService<ILogger<ContextWeaver>>();
    var backgroundQueue = sp.GetRequiredService<IBackgroundTaskQueue>();
    var chatClient = sp.GetRequiredService<ILLMClient>();
    var synthesizer = sp.GetRequiredService<IContextSynthesizer>();
    var configuration = sp.GetRequiredService<IConfiguration>();
    var librarianClient = sp.GetService<ILibrarianClient>();
    return new ContextWeaver(summarizer, logger, backgroundQueue, chatClient, synthesizer, configuration, librarianClient);
});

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
    
    return new ChatRequestHandler(chatClient, logger, sessionRepo, hub, attachmentStore, 
        attachOpts, bgQueue, scopeFactory, db, serviceProvider, contextWeaver, contextSynthesizer, 
        diagnosticsService, attachmentProcessor, mcpService, toolRegistryService, sessionSummarizer, settings);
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

// Register BatchProcessor in DI so MigrationController can use it
builder.Services.AddScoped<IBatchProcessor, BatchProcessor>();
builder.Services.AddScoped<IMcpService, McpService>();
builder.Services.AddSingleton<ToolRegistryService>(sp =>
{
    var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var logger = sp.GetRequiredService<ILogger<ToolRegistryService>>();
    return new ToolRegistryService(scopeFactory, logger);
});
builder.Services.AddHttpResiliencePolicies();

builder.Services.Configure<ScalarOptions>(options => { options.Title = builder.Configuration["Scalar:Title"] ?? "Sovereign Workshop API"; });

var app = builder.Build();

// Initialize the ToolRegistryService
using (var scope = app.Services.CreateScope())
{
    var toolRegistry = scope.ServiceProvider.GetRequiredService<ToolRegistryService>();
    await toolRegistry.InitializeAsync();
}

// Short redirect endpoints
app.MapGet("/", ctx => { ctx.Response.Redirect("/scalar/", permanent: false); return Task.CompletedTask; });
app.MapGet("/swagger", ctx => { ctx.Response.Redirect("/scalar/", permanent: false); return Task.CompletedTask; });

// Pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.MapScalarApiReference(options => options.AddDocument("v1", "SovereignWorkshop API", "/swagger/v1/swagger.json"));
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
                    app.Logger.LogInformation("Startup probe: Librarian reachable at {BaseUrl}", app.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000");
                }
                else
                {
                    app.Logger.LogWarning("Startup probe: Librarian health check returned {StatusCode}", resp.StatusCode);
                }
            }
            catch (Exception ex)
            {
                app.Logger.LogWarning(ex, "Startup probe: failed to call Librarian health endpoint.");
            }
        }
        else
        {
            app.Logger.LogInformation("Startup probe: ILibrarianClient not registered; skipping Librarian health check.");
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