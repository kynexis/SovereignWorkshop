using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Adapters.Adapters;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Weaver.Api.Interfaces;
using SovereignWorkshop.Weaver.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Add logging, configuration, etc. as needed
builder.Services.AddControllers();

// Register Weaver library services (WeaverSummarizer, BatchProcessor, ContextSynthesizer, SessionSummarizer, etc.)
// If you keep them in separate library, reference the library and register here just like in your original Program.cs
builder.Services.AddScoped<IBackgroundTaskQueue, BackgroundTaskQueue>();
builder.Services.AddScoped<ILLMClient, LlamaServerAdapter>();
builder.Services.AddScoped<ITokenCountingClient, VertexClientAdapter>();
builder.Services.AddScoped<ISummarizer, WeaverSummarizer>();
builder.Services.AddScoped<ISessionSummarizer, SessionSummarizer>();
builder.Services.AddScoped<IBatchProcessor, BatchProcessor>();
builder.Services.AddScoped<IContextSynthesizer, ContextSynthesizer>();
builder.Services.AddScoped<IContextWeaver, ContextWeaver>();

// Register ILibrarianClient if Weaver needs to call Librarian directly (or allow host to be configured)
builder.Services.AddHttpClient("Librarian.Intake");
builder.Services.AddScoped<ILibrarianClient, LibrarianClient>();

// Configure the HttpClient for the LlamaServerAdapter to point to the VL model llama-server for Weaver.
// This uses a dedicated config key so the Weaver host can be configured independently of the Librarian.
builder.Services.AddHttpClient("LlamaServer.Weaver", client =>
{
    var endpoint = builder.Configuration["Weaver:Endpoint"]
                   ?? builder.Configuration["LlamaServer:Archivist:LibrarianEndpoint"]
                   ?? "http://localhost:8081";
    client.BaseAddress = new Uri(endpoint);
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