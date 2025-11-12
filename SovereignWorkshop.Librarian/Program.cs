using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Librarian.Chroma;

var builder = WebApplication.CreateBuilder(args);

// Configuration keys
var chromaEndpoint = builder.Configuration["Chroma:Endpoint"] ?? "http://archivist:8000";

// Add services
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Register Chroma HttpClient (copied Chroma client will use this)
builder.Services.AddHttpClient<ChromaClient>(client =>
{
    client.BaseAddress = new Uri(chromaEndpoint);
});

// Register the Librarian service
builder.Services.AddSingleton<ILibrarianService, LibrarianService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();