using Microsoft.EntityFrameworkCore;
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
    new Chunker(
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

// Register vector-store implementation that encapsulates embedding + Chroma upsert logic
builder.Services.AddScoped<IVectorStore, ChromaVectorStore>();

// Register the Librarian service as scoped (controllers/requests get a scoped instance).
builder.Services.AddScoped<ILibrarianService, LibrarianService>();

// Register Librarian Decision service (Layer 2 LLM)
builder.Services.AddScoped<ILibrarianDecisionService, LibrarianDecisionService>();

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

var app = builder.Build();

if (app.Environment.IsDevelopment() || enableSwaggerInNonDev)
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

// --- Startup recovery: re-process any pending ArchivalDecisions via Layer1 pipeline ---
// Create a scope and try to find pending decisions; re-run Layer1 evaluation for associated revelations.
// This is intentionally best-effort: failures are logged but do not stop app startup.
using (var scope = app.Services.CreateScope())
{
    try
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogInformation("Startup recovery: scanning for pending ArchivalDecisions...");

        var db = scope.ServiceProvider.GetRequiredService<LibrarianDbContext>();
        var librarianService = scope.ServiceProvider.GetRequiredService<ILibrarianService>();

        // Query distinct RevelationItemIds for pending decisions
        var pendingIds = await db.Set<ArchivalDecision>()
            .Where(ad => ad.Decision == "Pending" && ad.RevelationItemId != null)
            .Select(ad => ad.RevelationItemId!.Value)
            .Distinct()
            .ToListAsync()
            .ConfigureAwait(false);

        if (pendingIds != null && pendingIds.Count > 0)
        {
            logger.LogInformation("Startup recovery: found {Count} pending ArchivalDecision(s); invoking Layer1 evaluation.", pendingIds.Count);
            // EvaluateLayer1ForRevelationsAsync is public on LibrarianService and will call PerformLayer1DecisionAsync for each id.
            await librarianService.EvaluateLayer1ForRevelationsAsync(pendingIds, collectionName: null, CancellationToken.None).ConfigureAwait(false);
            logger.LogInformation("Startup recovery: queued/evaluated pending decisions (Layer1) for {Count} revelations.", pendingIds.Count);
        }
        else
        {
            logger.LogInformation("Startup recovery: no pending ArchivalDecisions found.");
        }
    }
    catch (Exception ex)
    {
        // Log and continue startup — recovery is best-effort and must not prevent the app from running.
        var fallbackLogger = scope.ServiceProvider.GetService<ILogger<Program>>();
        fallbackLogger?.LogWarning(ex, "Startup recovery: failed to scan/process pending ArchivalDecisions (continuing startup).");
    }
}

app.Run();