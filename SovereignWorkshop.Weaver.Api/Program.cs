using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualBasic.CompilerServices;
using SovereignWorkshop.Adapters;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Utils.Http;
using SovereignWorkshop.Weaver.Api.Interfaces;
using SovereignWorkshop.Weaver.Api.Services;
using BackgroundTaskQueue = SovereignWorkshop.Librarian.Services.BackgroundTaskQueue;

var builder = WebApplication.CreateBuilder(args);

// Add logging, configuration, etc. as needed
builder.Services.AddControllers();

// Register Weaver library services (WeaverSummarizer, BatchProcessor, ContextSynthesizer, SessionSummarizer, etc.)
// If you keep them in separate library, reference the library and register here just like in your original Program.cs
builder.Services.AddScoped<IBackgroundTaskQueue, BackgroundTaskQueue>();

// Register SlotQueueManager for per-slot prioritized queues (singleton)
builder.Services.AddSingleton<ISlotQueueManager, SlotQueueManager>();

// Bind LLM settings once so we can conditionally register adapters based on configuration
var llmSettings = builder.Configuration.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();
builder.Services.AddSingleton(llmSettings);

// Always-available local LlamaServer adapter registration (doesn't require cloud env vars)
builder.Services.AddScoped<ILLMClient>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerAdapter>>();
    var cfg = sp.GetRequiredService<IConfiguration>();
    // Use the Weaver-specific named HttpClient which is configured below ("LlamaServer.Weaver")
    return new LlamaServerAdapter(httpFactory, logger, cfg, clientName: "LlamaServer.Weaver");
});


// Conditionally register cloud adapters only when requested by LLMSettings.
// This prevents the Weaver host from failing at runtime when cloud env vars are missing.
if (llmSettings.UseVertexAi)
{
    builder.Services.AddScoped<VertexEmbeddingGenerator>(sp =>
    {
        var cfg = sp.GetRequiredService<IConfiguration>();
        var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
        var projectId = cfg.GetValue<string?>("GCP_PROJECT_ID") ?? cfg.GetValue<string?>("GeminiChat:GcpProjectId");
        var region = cfg.GetValue<string?>("GCP_REGION") ?? cfg.GetValue<string?>("GeminiChat:GcpRegion");
        var model = cfg.GetValue<string?>("GeminiEmbed:Model")
                    ?? cfg.GetValue<string?>("GeminiChat:EmbedModel")
                    ?? cfg.GetValue<string?>("LLMSettings:LocalEmbeddingModelName")
                    ?? "textembedding-gecko";
        var logger = sp.GetRequiredService<ILogger<VertexEmbeddingGenerator>>();

        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(region))
        {
            throw new InvalidOperationException("Vertex embedding requested (UseVertexAi=true) but GCP_PROJECT_ID or GCP_REGION is not set in configuration/environment.");
        }

        return new VertexEmbeddingGenerator(httpFactory, projectId, region, model, logger: logger, apiKey: null);
    });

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
            throw new InvalidOperationException("Vertex client requested (UseVertexAi=true) but GCP_PROJECT_ID or GCP_REGION is not set in configuration/environment.");
        }

        return new VertexClientAdapter(projectId, region, model, logger, resilientFactory, vertexEmbeddingGenerator, attachmentStoreV, attachOptsV);
    });

}
else
{
    // Log at startup that Vertex services were not registered for this host.
    builder.Services.AddSingleton<object>(sp =>
    {
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
        logger.LogDebug("Vertex services not registered (UseVertexAi=false) for Weaver host.");
        return new object();
    });
}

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

// Register concrete generator after provider to avoid startup validation failures.
builder.Services.AddScoped<OpenAiEmbeddingGenerator>();

// Register concrete TokenCountingClient so factory code that does GetRequiredService<TokenCountingClient>() succeeds.
builder.Services.AddScoped<TokenCountingClient>();

// Register ITokenCountingClient for Weaver host to use for token counting.
builder.Services.AddSingleton<ITokenCountingClient, TokenCountingClient>(); // Why are there two TokenCountingClient registrations? I have no idea.

// Register other Weaver services that do not require cloud creds
builder.Services.AddScoped<ISummarizer, WeaverSummarizer>();
builder.Services.AddScoped<ISessionSummarizer, SessionSummarizer>();
builder.Services.AddScoped<IBatchProcessor, BatchProcessor>();
builder.Services.AddScoped<IContextSynthesizer, ContextSynthesizer>();
builder.Services.AddScoped<IContextWeaver, ContextWeaver>();

// TODO: Add HTTP Polly policies for Weaver API calls (When package manager works)

// Register ILibrarianClient if Weaver needs to call Librarian directly (or allow host to be configured)
var librarianBase = builder.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000";

// Ensure the named HttpClients that LibrarianClient expects are registered so
// LibrarianClient.CreateClient("Librarian.Retrieve"/"Librarian.Intake") returns configured clients.
builder.Services.AddHttpClient("Librarian.Retrieve", client =>
{
    client.BaseAddress = new Uri(librarianBase);
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddHttpClient("Librarian.Intake", client =>
{
    client.BaseAddress = new Uri(librarianBase);
    client.Timeout = TimeSpan.FromSeconds(60);
});

// Replace typed-client registration with a factory that constructs LibrarianClient using IHttpClientFactory
builder.Services.AddScoped<ILibrarianClient>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LibrarianClient>>();
    return new LibrarianClient(httpFactory, logger);
});

// Configure the HttpClient for the LlamaServerAdapter to point to the VL model llama-server for Weaver.
// This uses a dedicated config key so the Weaver host can be configured independently of the Librarian.
builder.Services.AddHttpClient("LlamaServer.Weaver", client =>
{
    var endpoint = builder.Configuration["Weaver:Endpoint"] ?? "http://localhost:8080";
    client.BaseAddress = new Uri(endpoint);
    client.Timeout = TimeSpan.FromMinutes(10);
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRouting();
app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();