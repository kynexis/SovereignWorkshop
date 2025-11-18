using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Interfaces;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddDebug();

// Configuration keys
var chromaEndpoint = builder.Configuration["Chroma:Endpoint"] ?? "http://localhost:8000";
var ollamaEndpoint = builder.Configuration["Ollama:Archivist:Endpoint"] ?? builder.Configuration["Ollama:Endpoint"] ?? "http://localhost:11434";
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
builder.Services.AddHttpClient<ChromaClient>(client =>
{
    client.BaseAddress = new Uri(chromaEndpoint);
});

builder.Services.AddHttpClient("Ollama.Archivist", client =>
{
    client.BaseAddress = new Uri(ollamaEndpoint);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("Ollama:Archivist:TimeoutSeconds") ?? 30);
});

// register embedding provider using the named client
builder.Services.AddScoped<IEmbeddingProvider>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    var http = factory.CreateClient("Ollama.Archivist");
    var cfg = sp.GetRequiredService<IConfiguration>();
    var logger = sp.GetRequiredService<ILogger<OllamaEmbeddingProvider>>();
    return new OllamaEmbeddingProvider(http, cfg, logger);
});

// Register chunker for intake/chunking work
builder.Services.AddSingleton<IChunker>(sp =>
    new Chunker(
        new ChunkerOptions
        {
            MinChunkChars = 200,
            MaxChunkChars = 6000
        }));

// Register the shared intake queue as a singleton so controller, service and background worker share it.
builder.Services.AddSingleton<IIntakeQueue, IntakeQueue>();

// Register decision queue (bounded) and hosted worker for Layer 2 calls
builder.Services.AddSingleton<IDecisionQueue>(sp => new DecisionQueue(capacity: 1000));
builder.Services.AddHostedService<DecisionBackgroundWorker>();

// Register the Librarian repository used by the service
builder.Services.AddScoped<LibrarianRepository>();

// Register the Librarian service as scoped (controllers/requests get a scoped instance).
builder.Services.AddScoped<ILibrarianService, LibrarianService>();

// Register Librarian Decision service (Layer 2 LLM)
builder.Services.AddScoped<ILibrarianDecisionService, LibrarianDecisionService>();

// Register the background worker which will create a scope and run the LibrarianService queue loop.
// The worker is a singleton hosted service that resolves a scoped ILibrarianService inside a scope.
builder.Services.AddHostedService<LibrarianBackgroundWorker>();

// NEW: add a hosted service that warms the in-memory Chroma collection id cache on startup
builder.Services.AddHostedService<CollectionCacheWarmup>();

var app = builder.Build();

if (app.Environment.IsDevelopment() || enableSwaggerInNonDev)
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();