using SovereignWorkshop.Adapters.Adapters;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Illuminator.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Configure the HttpClient for the LlamaServerAdapter to point to the VL model llama-server.
builder.Services.AddHttpClient("LlamaServer.Illuminator", client =>
{
    var endpoint = builder.Configuration["LlamaServer:Illuminator:Endpoint"] ?? "http://localhost:8083";
    client.BaseAddress = new Uri(endpoint);
});

// Register the LlamaServerAdapter as the ILLMClient for the Illuminator service.
builder.Services.AddScoped<ILLMClient>(sp =>
{
    var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
    var logger = sp.GetRequiredService<ILogger<LlamaServerAdapter>>();
    var config = sp.GetRequiredService<IConfiguration>();
    // We explicitly use the "LlamaServer.Illuminator" named client from the factory.
    return new LlamaServerAdapter(httpClientFactory, logger, config, "LlamaServer.Illuminator");
});

// Register Illuminator Service
builder.Services.AddScoped<IIlluminatorService, IlluminatorService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.MapControllers(); // Map controller routes

app.Run();