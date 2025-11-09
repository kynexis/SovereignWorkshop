using System.ClientModel;
using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MEA = Microsoft.Extensions.AI;
using OpenAI;
using Polly;
using Scalar.AspNetCore;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.DependencyInjection;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Policies;
using SovereignWorkshopServer.Services;
using SovereignWorkshopServer.Services.Adapters;
using SovereignWorkshopServer.Services.BackgroundWorkers;
using SovereignWorkshopServer.Utils;
using SovereignWorkshopServer.Utils.BackgroundQueue;
using SovereignWorkshopServer.Utils.Converters;

#pragma warning disable SKEXP0010

Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Bind attachments config into DI
builder.Services.Configure<AttachmentsOptions>(
    builder.Configuration.GetSection("Attachments"));

// Optionally register a runtime-resolved AttachmentsOptions instance for convenience
builder.Services.AddSingleton(sp =>
{
    var cfg = sp.GetRequiredService<IOptions<AttachmentsOptions>>().Value;
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    // Resolve relative path against content root
    if (!Path.IsPathRooted(cfg.BasePath))
    {
        cfg.BasePath = Path.Combine(env.ContentRootPath, cfg.BasePath);
    }

    // Ensure folder exists
    try
    {
        Directory.CreateDirectory(cfg.BasePath);
    }
    catch
    {
        // ignore here; controllers should handle errors
    }

    return cfg;
});

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        // Keep property-name-insensitive behavior
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
        // Ensure DateTime values are serialized as explicit UTC (ISO-8601 with 'Z')
        options.JsonSerializerOptions.Converters.Add(new DateTimeUtcJsonConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddDbContext<ApplicationDbContext>(opts =>
    opts.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));


// --- Add CORS policy for React dev + register SignalR ---
builder.Services.AddCors(options =>
{
    options.AddPolicy("LocalDev", policy =>
    {
        policy.WithOrigins(
                // Vite dev server
                "http://localhost:5173",
                "https://localhost:5173",
                "http://127.0.0.1:5173",
                // Keep common React defaults just in case
                "http://localhost:3000",
                "http://127.0.0.1:3000"
            )
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials(); // needed for SignalR when using cookies/auth; harmless otherwise
    });
});

builder.Services.AddSignalR();

// Register in-memory repository and attachment store
builder.Services.AddScoped<IMessageRepository, EfMessageRepository>();

// Replace in-memory attachment store with DB-backed implementation
builder.Services.AddScoped<IAttachmentStore, EfAttachmentStore>();

// Register session repository
builder.Services.AddScoped<ISessionRepository, EfSessionRepository>();

// Register archive store
builder.Services.AddScoped<IArchiveStore, EfArchiveStore>();

// Register background queue and worker for session persistence
builder.Services.AddSingleton<IBackgroundTaskQueue, BackgroundTaskQueue>();
builder.Services.AddSingleton<IDiagnosticsService, DiagnosticsService>();

// Add hosted services
builder.Services.AddHostedService<SessionPersistenceWorker>();

// Configure a Gemini HttpClient with the Polly resilience policies
builder.Services.AddHttpClient("GeminiResilientClient")
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register Vertex ADC auth handler for HttpClient pipelines (ensures a fresh ADC access token is attached).
// VertexAuthHandler uses Google.Apis.Auth to obtain ADC tokens (Application Default Credentials).
builder.Services.AddTransient<VertexAuthHandler>();

// Configure a Vertex HttpClient with the Polly resilience policies + VertexAuthHandler
builder.Services.AddHttpClient("VertexResilientClient")
    .AddHttpMessageHandler<VertexAuthHandler>()
    .AddPolicyHandler((sp, request) => sp.GetRequiredService<IAsyncPolicy<HttpResponseMessage>>());

// Register the concrete GeminiClientAdapter with a resilient HttpClient pipeline
builder.Services.AddScoped<GeminiClientAdapter>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var logger = sp.GetRequiredService<ILogger<GeminiClientAdapter>>();
    var apiKey = cfg.GetValue<string?>("GeminiChat:ApiKey");
    var model = cfg.GetValue<string?>("GeminiChat:Model");

    // Get the main factory from DI
    var mainHttpClientFactory = sp.GetRequiredService<IHttpClientFactory>();

    // Create our special factory that forces the creation of the named client with our policies
    var resilientFactory = new ResilientHttpClientFactory(mainHttpClientFactory, "GeminiResilientClient");
    
    // Resolve and pass the GeminiEmbeddingGenerator so the adapter is constructed with a non-null embedding generator.
    var geminiEmbeddingGenerator = sp.GetRequiredService<GeminiEmbeddingGenerator>();
    
    // Resolve attachment store and options for adapter (so it can send inline bytes or build URLs)
    var attachmentStore = sp.GetRequiredService<IAttachmentStore>();
    var attachOpts = sp.GetRequiredService<AttachmentsOptions>();

    // Pass the resilient factory into the client so it's used by the underlying GenerativeModel.
    return new GeminiClientAdapter(apiKey, model, logger, resilientFactory, geminiEmbeddingGenerator, attachmentStore, attachOpts);

});

// Register VertexAIClientAdapter (project/region-based access)
builder.Services.AddScoped<VertexAIClientAdapter>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var logger = sp.GetRequiredService<ILogger<VertexAIClientAdapter>>();
    var projectId = cfg.GetValue<string?>("GeminiChat:GcpProjectId") ?? cfg.GetValue<string?>("GCP_PROJECT_ID");
    var region = cfg.GetValue<string?>("GeminiChat:GcpRegion") ?? cfg.GetValue<string?>("GCP_REGION");
    var model = cfg.GetValue<string?>("GeminiChat:Model");

    var mainHttpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
    var resilientFactory = new ResilientHttpClientFactory(mainHttpClientFactory, "VertexResilientClient");
    
    // Resolve and pass the VertexEmbeddingGenerator so the adapter is constructed with a non-null embedding generator.
    var vertexEmbeddingGenerator = sp.GetRequiredService<VertexEmbeddingGenerator>();
    
    // Resolve attachment store and options for adapter (so it can send inline bytes or build URLs)
    var attachmentStoreV = sp.GetRequiredService<IAttachmentStore>();
    var attachOptsV = sp.GetRequiredService<AttachmentsOptions>();

    return new VertexAIClientAdapter(projectId, region, model, logger, resilientFactory, vertexEmbeddingGenerator, attachmentStoreV, attachOptsV);
});

// --- Embedding generator registrations ---
// Register provider-specific embedding generators so we can resolve MEA.IEmbeddingGenerator<> to the correct implementation.
// Register Gemini embedding generator (used when Gemini/GenerativeAI-based embeddings are desired).
builder.Services.AddScoped<GeminiEmbeddingGenerator>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var apiKey = cfg.GetValue<string?>("GEMINI_EMBED_API_KEY") ?? cfg.GetValue<string?>("GeminiChat:EmbedApiKey");
    var model = cfg.GetValue<string?>("GeminiChat:EmbedModel") ?? cfg.GetValue<string?>("LLMSettings:GeminiEmbedModel");
    return new GeminiEmbeddingGenerator(httpFactory, apiKey, model);
});

// Register Vertex embedding generator (separate robust implementation for Vertex REST predict)
builder.Services.AddScoped<VertexEmbeddingGenerator>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var projectId = cfg.GetValue<string?>("GCP_PROJECT_ID") ?? cfg.GetValue<string?>("GeminiChat:GcpProjectId");
    var region = cfg.GetValue<string?>("GCP_REGION") ?? cfg.GetValue<string?>("GeminiChat:GcpRegion");
    var model = cfg.GetValue<string?>("GeminiEmbed:Model") ?? cfg.GetValue<string?>("GeminiChat:EmbedModel") ?? cfg.GetValue<string?>("LLMSettings:LocalEmbeddingModelName") ?? "textembedding-gecko";
    // We expect ADC to be configured for Vertex; no apiKey by default.
    var logger = sp.GetRequiredService<ILogger<VertexEmbeddingGenerator>>();
        return new VertexEmbeddingGenerator(
                httpFactory,
                projectId ?? throw new InvalidOperationException("GCP_PROJECT_ID is required for Vertex embedding generator."),
                region ?? throw new InvalidOperationException("GCP_REGION is required for Vertex embedding generator."),
                model,
            logger: logger, apiKey: null);
});

// Register the provider-agnostic GenericEmbeddingGenerator which delegates to ILLMClient.GenerateEmbeddingsAsync.
// This is useful when you want to run embeddings through SKClientAdapter (kernel/local embedding).
builder.Services.AddScoped<GenericEmbeddingGenerator>();

// Resolve the MEA embedding generator interface to the appropriate concrete implementation based on configuration.
// Preference order:
//  - If configuration requests Vertex embeddings, use VertexEmbeddingGenerator.
//  - If configuration requests Gemini embeddings, use GeminiEmbeddingGenerator (handles its own batching/HTTP calls).
//  - Otherwise, use GenericEmbeddingGenerator which delegates to the configured ILLMClient (Kernel/local embedding).
builder.Services.AddScoped<MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var llmSettings = cfg.GetSection("LLMSettings").Get<LLMSettings>() ?? new LLMSettings();

    if (llmSettings.UseVertexAI)
    {
        return sp.GetRequiredService<VertexEmbeddingGenerator>();
    }

    if (llmSettings.UseGemini)
    {
        // Use the Gemini provider implementation (handles its own batching/HTTP calls).
        return sp.GetRequiredService<GeminiEmbeddingGenerator>();
    }

    // Default: use the generic adapter that delegates to the configured ILLMClient (e.g., SKClientAdapter -> Kernel embedding).
    return sp.GetRequiredService<GenericEmbeddingGenerator>();
});


// Configure LLM settings and register as a singleton
var llmSettings = builder.Configuration.GetSection("LLMSettings").Get<LLMSettings>() ?? new LLMSettings();
builder.Services.AddSingleton(llmSettings);

// Register a singleton Kernel instance so ContextWeaver and others can reuse it.
builder.Services.AddSingleton<Kernel>(sp =>
{
    var kernelBuilder = Kernel.CreateBuilder();

    // Retrieve llmSettings from DI
    var currentLlmSettings = sp.GetRequiredService<LLMSettings>();

    if (currentLlmSettings.UseGemini)
    {
        kernelBuilder.AddGoogleAIGeminiChatCompletion(currentLlmSettings.GeminiModelName ?? "gemini-2.5-flash", currentLlmSettings.GeminiApiKey ?? string.Empty);
    }

    if (currentLlmSettings.UseLocalLLM)
    {
        kernelBuilder.AddOpenAIChatCompletion(
            modelId: currentLlmSettings.LocalLLMModelName ?? "llama3",
            apiKey: "sk-no-key-required",
            endpoint: new Uri(currentLlmSettings.LocalLLMEndpoint ?? "http://localhost:11434/v1"));

        if (currentLlmSettings.UseLocalEmbedding)
        {
            var clientOptions = new OpenAIClientOptions
            {
                Endpoint = new Uri(currentLlmSettings.LocalLLMEndpoint ?? "http://localhost:11434/v1")
            };
            var credential = new ApiKeyCredential("sk-no-key-required");
            var openAIEmbeddingClient = new OpenAIClient(credential, clientOptions);

            kernelBuilder.AddOpenAIEmbeddingGenerator(
                modelId: currentLlmSettings.LocalEmbeddingModelName ?? "nomic-embed-text",
                openAIClient: openAIEmbeddingClient);
        }
    }

    var kernel = kernelBuilder.Build();

    // Import the lightweight native plugin once during Kernel construction.
    kernel.ImportPluginFromObject(new SovereignWorkshopServer.Services.Plugins.ContextProcessingPlugin(), "ContextProcessing");

    return kernel;
});

// Register the ITokenCountingClient so consumers can depend on the interface.
// If Vertex is enabled use Vertex adapter for token counting; otherwise use Gemini adapter.
builder.Services.AddScoped<ITokenCountingClient>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var llmSettingsLocal = cfg.GetSection("LLMSettings").Get<LLMSettings>() ?? new LLMSettings();

    if (llmSettingsLocal.UseVertexAI)
    {
        return sp.GetRequiredService<VertexAIClientAdapter>();
    }
    else
    {
        return sp.GetRequiredService<GeminiClientAdapter>();
    }
});

// Register the abstracted LLM client based on configuration
builder.Services.AddScoped<ILLMClient>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var llmSettings = config.GetSection("LLMSettings").Get<LLMSettings>() ?? new LLMSettings();

    if (llmSettings.UseLocalLLM)
    {
        var kernel = sp.GetRequiredService<Kernel>();
        var logger = sp.GetRequiredService<ILogger<SKClientAdapter>>();
        // Resolve the MEA embedding generator (provider-agnostic) from DI and pass it to SKClientAdapter.
        var genericEmbeddingGenerator = sp.GetRequiredService<GenericEmbeddingGenerator>();
        return new SKClientAdapter(kernel, logger, genericEmbeddingGenerator);
    }
    else if (llmSettings.UseVertexAI)
    {
        return sp.GetRequiredService<VertexAIClientAdapter>();
    }
    else
    {
        return sp.GetRequiredService<GeminiClientAdapter>();
    }
});

// Register Codex service
builder.Services.AddScoped<ICodexService, CodexService>();

// Register Summarizer service (use the vendor-agnostic GenericSummarizer)
// It will use the configured ITokenCountingClient and ILLMClient (these are already wired to GeminiClientAdapter or SKClientAdapter).
builder.Services.AddScoped<ISummarizer>(sp =>
{
    var tokenCounter = sp.GetRequiredService<ITokenCountingClient>();
    var llmClient = sp.GetRequiredService<ILLMClient>();
    var logger = sp.GetRequiredService<ILogger<GenericSummarizer>>();
    return new GenericSummarizer(tokenCounter, llmClient, logger);
});

// Register Context Synthesizer service
builder.Services.AddScoped<IContextSynthesizer, ContextSynthesizer>();

// Register Weaver service
builder.Services.AddScoped<IContextWeaver>(sp =>
{
    var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var summarizer = sp.GetRequiredService<ISummarizer>();
    var logger = sp.GetRequiredService<ILogger<ContextWeaver>>();
    var backgroundQueue = sp.GetRequiredService<IBackgroundTaskQueue>();

    // Resolve the configured chat client via the ILLMClient abstraction so ContextWeaver can work with Gemini/Vertex/Local later.
    var chatClient = sp.GetRequiredService<ILLMClient>();
    var kernel = sp.GetRequiredService<Kernel>();
    return new ContextWeaver(scopeFactory, summarizer, logger, backgroundQueue, chatClient, kernel);
});

// Register AttachmentProcessor
builder.Services.AddScoped<IAttachmentProcessor, AttachmentProcessor>();

// Register an HttpClient configured for the external MCP server.
// Read base address from configuration key "McpServer:BaseAddress" (e.g. "http://localhost:5150/")
builder.Services.AddHttpClient("McpServer", (sp, client) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var baseAddr = cfg["McpServer:BaseAddress"] ?? "http://localhost:5150/";
    client.BaseAddress = new Uri(baseAddr);
    client.Timeout = TimeSpan.FromSeconds(30); // tweak as needed
});

// Register tool execution policies (centralized)
builder.Services.AddToolExecutionPolicies(opts =>
{
    // optionally override defaults:
    opts.Timeout = TimeSpan.FromSeconds(20);
    opts.RetryCount = 1;
    opts.BulkheadMaxParallelization = 4;
    opts.BulkheadMaxQueuingActions = 8;
    opts.CircuitExceptionsAllowedBeforeBreaking = 3;
    opts.CircuitDuration = TimeSpan.FromSeconds(30);
});

// Register MCP service (WorkshopServer-side)
builder.Services.AddScoped<IMcpService, McpService>();

// Add resilience policies for Gemini client
builder.Services.AddGoogleResiliencePolicies();

// Register Workshop Memory (Gemini embeddings + Chroma) on server
// Skip WorkshopMemory when VertexAI is enabled to avoid falling back to Gemini embeddings/RAG.
builder.Services.AddWorkshopMemory(builder.Configuration);


// Optional: configure Scalar global options (title shown in the UI)
builder.Services.Configure<ScalarOptions>(options =>
{
    options.Title = builder.Configuration["Scalar:Title"] ?? "Sovereign Workshop API";
});

var app = builder.Build();

// Redirect the app root and the old /swagger UI path to Scalar UI so launches open the new docs by default.
// This is intentionally unconditional so tooling that opens the root or /swagger will be forwarded.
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

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    // Serve the generated OpenAPI JSON (so Scalar can consume it).
    // We intentionally do NOT call UseSwaggerUI() because Scalar will be the UI.
    app.UseSwagger(); // serves /swagger/v1/swagger.json

    // Map Scalar UI and point it at the Swashbuckle-generated JSON.
    // The AddDocument call's third parameter is the path to the OpenAPI JSON.
    // If you later change swagger route template, update that path accordingly.
    app.MapScalarApiReference(options =>
    {
        options.AddDocument("v1", "SovereignWorkshop API", "/swagger/v1/swagger.json");
    });
}
else
{
    // Optionally expose Scalar in non-dev behind auth if desired.
}


app.UseHttpsRedirection();

// Make sure CORS is applied before MapHub
app.UseCors("LocalDev");

var attachOpts = app.Services.GetService<AttachmentsOptions>();
if (attachOpts != null && attachOpts.ServeFilesFromStatic && Directory.Exists(attachOpts.BasePath))
{
    var fileProvider = new PhysicalFileProvider(attachOpts.BasePath);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fileProvider,
        RequestPath = "/Attachments"
    });
}

// Apply CORS at endpoint level as well (in addition to global UseCors) for clarity
app.MapControllers().RequireCors("LocalDev");

// Map the SignalR hub endpoint
app.MapHub<ChatHub>("/hubs/chat").RequireCors("LocalDev");

app.Run();