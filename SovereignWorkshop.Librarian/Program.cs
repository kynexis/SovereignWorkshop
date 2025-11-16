using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Interfaces;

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

// Register the shared intake queue as a singleton so controller, service and background worker share it.
builder.Services.AddSingleton<IIntakeQueue, IntakeQueue>();

// Register the Librarian repository used by the service
builder.Services.AddScoped<SovereignWorkshop.Librarian.Repositories.LibrarianRepository>();

// Register the Librarian service as scoped (controllers/requests get a scoped instance).
builder.Services.AddScoped<ILibrarianService, LibrarianService>();

// Register the background worker which will create a scope and run the LibrarianService queue loop.
// The worker is a singleton hosted service that resolves a scoped ILibrarianService inside a scope.
builder.Services.AddHostedService<LibrarianBackgroundWorker>();

var app = builder.Build();

if (app.Environment.IsDevelopment() || enableSwaggerInNonDev)
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();