using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Adapters;
using SovereignWorkshop.Adapters.Embeddings;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Utils.Http;
using SovereignWorkshop.Weaver.Api.Interfaces;
using SovereignWorkshop.Weaver.Api.Services;
using BackgroundTaskQueue = SovereignWorkshop.Core.BackgroundTaskQueue;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();

builder.Services.AddScoped<IBackgroundTaskQueue, BackgroundTaskQueue>();
builder.Services.AddSingleton<ISlotQueueManager, SlotQueueManager>();

var llmSettings = builder.Configuration.GetSection("LLMSettings").Get<LlmSettings>() ?? new LlmSettings();
builder.Services.AddSingleton(llmSettings);

// Always-available local LlamaServer adapter
builder.Services.AddScoped<ILLMClient>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerAdapter>>();
    var cfg = sp.GetRequiredService<IConfiguration>();
    return new LlamaServerAdapter(httpFactory, logger, cfg, clientName: "LlamaServer.Weaver");
});

// Register TEI Embedding client (port 8082)
var teiEmbeddingEndpoint = builder.Configuration["TEI:EmbeddingEndpoint"] ?? "http://localhost:8082";
builder.Services.AddHttpClient("TEI.Embedding", client =>
{
    client.BaseAddress = new Uri(teiEmbeddingEndpoint);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("TEI:TimeoutSeconds") ?? 300);
});

// Register TEI embedding provider
builder.Services.AddScoped<TeiEmbeddingProvider>();

// register IEmbeddingProvider
builder.Services.AddScoped<IEmbeddingProvider>(sp =>
    sp.GetRequiredService<TeiEmbeddingProvider>());

// Register other Weaver services
builder.Services.AddScoped<ISummarizer, WeaverSummarizer>();
builder.Services.AddScoped<IBatchProcessor, BatchProcessor>();

// Register ILibrarianClient
var librarianBase = builder.Configuration["Librarian:BaseUrl"] ?? "http://archivist:5000";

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

builder.Services.AddScoped<ILibrarianClient>(sp =>
{
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LibrarianClient>>();
    return new LibrarianClient(httpFactory, logger);
});

// Configure the HttpClient for the LlamaServerAdapter for Weaver.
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
