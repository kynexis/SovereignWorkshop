using System;
using System.IO;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Adapters;
using SovereignWorkshop.Adapters.Embeddings;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddDebug();

// Configuration keys
var chromaEndpoint = builder.Configuration["Chroma:Endpoint"] ?? "http://localhost:8000";
var llamaServerLibrarianEndpoint = builder.Configuration["LlamaServer:Archivist:LibrarianEndpoint"] ?? "http://localhost:8081";
var llamaServerEmbeddingEndpoint = builder.Configuration["LlamaServer:Archivist:EmbeddingEndpoint"] ?? "http://localhost:8082";
var enableSwaggerInNonDev = builder.Configuration.GetValue<bool?>("Swagger:EnableOnNonDev") ?? false;

// Add services
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddDbContext<LibrarianDbContext>(options =>
{
    var conn = builder.Configuration.GetConnectionString("LibrarianDb");
    if (string.IsNullOrWhiteSpace(conn))
    {
        // default to a local sqlite file in content root
        var dbPath = Path.Combine(builder.Environment.ContentRootPath, "librarian.db");
        conn = $"Data Source={dbPath}";
    }
    options.UseSqlite(conn);
});

// Register Chroma HttpClient (copied Chroma client will use this)
builder.Services
    .AddHttpClient<IChromaClient, ChromaClient>(client => { client.BaseAddress = new Uri(chromaEndpoint); });


// Register named clients for LlamaServer Archivist endpoints
builder.Services.AddHttpClient("LlamaServer.Archivist.Librarian", client =>
{
    client.BaseAddress = new Uri(llamaServerLibrarianEndpoint);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Archivist:TimeoutSeconds") ?? 300);
});

// Register the LlamaServerAdapter as the application's ILLMClient and point it at the Archivist named client.
// We use a factory so we can inject the named client name the adapter expects.
builder.Services.AddScoped<ILLMClient>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerAdapter>>();
    var cfg = sp.GetRequiredService<IConfiguration>();
    // Pass the named client the adapter should use (this must match the AddHttpClient name above)
    var clientName = "LlamaServer.Archivist.Librarian";
    return new LlamaServerAdapter(factory, logger, cfg, clientName);
});

// Register a named embedding client that matches the name used by LlamaServerEmbeddingProvider ("LlamaServer.Embedding")
builder.Services.AddHttpClient("LlamaServer.Archivist.Embedding", client =>
{
    client.BaseAddress = new Uri(llamaServerEmbeddingEndpoint);
    client.Timeout =
        TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("LlamaServer:Archivist:TimeoutSeconds") ?? 300);
});

// Register embedding provider
builder.Services.AddScoped<IEmbeddingProvider>(sp =>
{
    // LlamaServerEmbeddingProvider expects an IHttpClientFactory in its constructor.
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    var cfg = sp.GetRequiredService<IConfiguration>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerEmbeddingProvider>>();
    return new LlamaServerEmbeddingProvider(factory, cfg, logger);
});

// Register chunker for intake/chunking work
builder.Services.AddSingleton<IChunker>(sp =>
    new BookChunker(
        new ChunkerOptions
        {
            MinChunkChars = 200,
            MaxChunkChars = 4000
        }));

// Register the shared intake queue as a singleton so controller, service and background worker share it.
builder.Services.AddSingleton<IIntakeQueue, IntakeQueue>();

// Register decision queue (bounded) and hosted worker for Layer 2 calls
builder.Services.AddSingleton<IDecisionQueue>(sp => new DecisionQueue(capacity: 1000));
builder.Services.AddHostedService<DecisionBackgroundWorker>();

// Register the Librarian repository used by the service
builder.Services.AddScoped<LibrarianRepository>(sp =>
{
    var db = sp.GetRequiredService<LibrarianDbContext>();
    return new LibrarianRepository(db);
});

// Register archive store implementation that uses EF Core
builder.Services.AddScoped<IArchiveStore, EfArchiveStore>();

// Register vector-store implementation that encapsulates embedding + Chroma upsert logic
builder.Services.AddScoped<IVectorStore, ChromaVectorStore>();

// Register the Librarian service as scoped (controllers/requests get a scoped instance).
builder.Services.AddScoped<ILibrarianService, LibrarianService>();

// Register Librarian Decision service (Layer 2 LLM)
builder.Services.AddScoped<ILibrarianDecisionService, LibrarianDecisionService>();

// Register Session Summary Service
builder.Services.AddScoped<ISessionSummaryService, SessionSummaryService>();

// Register Reranker Service (2B model on System B)
builder.Services.AddScoped<IRerankerService, RerankerService>();

// Register Librarian Context Synthesizer (4B model on System B)
builder.Services.AddScoped<LibrarianContextSynthesizer>();

// Register the background worker which will create a scope and run the LibrarianService queue loop.
// The worker is a singleton hosted service that resolves a scoped ILibrarianService inside a scope.
builder.Services.AddHostedService<LibrarianBackgroundWorker>();

// NEW: add a hosted service that warms the in-memory Chroma collection id cache on startup
builder.Services.AddHostedService<CollectionCacheWarmup>();

// Register a simple in-process background task queue used by controllers to enqueue non-critical work.
// Provide a hosted worker that executes queued delegates with graceful shutdown support.
// builder.Services.AddSingleton<IBackgroundTaskQueue, BackgroundTaskQueue>();
builder.Services.AddSingleton<IBackgroundTaskQueue>(sp => new BackgroundTaskQueue(sp));
builder.Services.AddHostedService<BackgroundTaskQueueWorker>();

// Register SlotQueueManager for per-slot prioritized queues (singleton)
builder.Services.AddSingleton<ISlotQueueManager, SlotQueueManager>(); // <-- LlamaServer slot queue manager

// NEW: register the one-shot recovery hosted service (run in background after host starts)
builder.Services.AddHostedService<RecoveryHostedService>();

var app = builder.Build();

if (app.Environment.IsDevelopment() || enableSwaggerInNonDev)
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();