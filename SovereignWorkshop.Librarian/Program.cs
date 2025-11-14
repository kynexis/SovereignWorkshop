using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Interfaces;

var builder = WebApplication.CreateBuilder(args);

// Configuration keys
var chromaEndpoint = builder.Configuration["Chroma:Endpoint"] ?? "http://localhost:8000";
var ollamaEndpoint = builder.Configuration["Ollama:Archivist:Endpoint"] ?? builder.Configuration["Ollama:Endpoint"] ?? "http://localhost:11434";
var enableSwaggerInNonDev = builder.Configuration.GetValue<bool?>("Swagger:EnableOnNonDev") ?? false;

// Add services
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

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


// Register the Librarian service
builder.Services.AddSingleton<ILibrarianService, LibrarianService>();

var app = builder.Build();

if (app.Environment.IsDevelopment() || enableSwaggerInNonDev)
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();