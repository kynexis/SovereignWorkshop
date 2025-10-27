using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.DependencyInjection;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Interfaces.Gemini;
using SovereignWorkshopServer.Policies;
using SovereignWorkshopServer.Services;
using SovereignWorkshopServer.Services.Gemini;
using SovereignWorkshopServer.Utils.BackgroundQueue;

Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Bind attachments config into DI
builder.Services.Configure<AttachmentsOptions>(
    builder.Configuration.GetSection("Attachments"));

// Optionally register a runtime-resolved AttachmentsOptions instance for convenience
builder.Services.AddSingleton(sp =>
{
    var cfg = sp.GetRequiredService<IOptions<AttachmentsOptions>>().Value;
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    // Resolve relative path against content root
    if (!Path.IsPathRooted(cfg.BasePath))
    {
        cfg.BasePath = Path.Combine(env.ContentRootPath, cfg.BasePath);
    }
    // Ensure folder exists
    try
    {
        Directory.CreateDirectory(cfg.BasePath);
    }
    catch
    {
        // ignore here; controllers should handle errors
    }
    return cfg;
});

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddDbContext<ApplicationDbContext>(opts =>
    opts.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));


// --- Add CORS policy for React dev + register SignalR ---
builder.Services.AddCors(options =>
{
    options.AddPolicy("LocalDev", policy =>
    {
        policy.WithOrigins(
                // Vite dev server
                "http://localhost:5173",
                "https://localhost:5173",
                "http://127.0.0.1:5173",
                // Keep common React defaults just in case
                "http://localhost:3000",
                "http://127.0.0.1:3000"
            )
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials(); // needed for SignalR when using cookies/auth; harmless otherwise
    });
});

builder.Services.AddSignalR();

// Register in-memory repository and attachment store (replace later with persistent implementations)
builder.Services.AddScoped<IMessageRepository, EfMessageRepository>();

// Replace in-memory attachment store with DB-backed implementation
builder.Services.AddScoped<IAttachmentStore, EfAttachmentStore>();

// Register session repository
builder.Services.AddScoped<ISessionRepository, EfSessionRepository>();

// Register archive store
builder.Services.AddScoped<IArchiveStore, EfArchiveStore>();

// Register background queue and worker for session persistence
builder.Services.AddSingleton<IBackgroundTaskQueue, BackgroundTaskQueue>(sp =>
{
    // small bounded capacity to provide backpressure; null/unbounded if you prefer
    return new BackgroundTaskQueue(capacity: 1000);
});
builder.Services.AddHostedService<SovereignWorkshopServer.Services.BackgroundWorkers.SessionPersistenceWorker>();


// Register the concrete SovereignGeminiClient so controllers/services can resolve it.
// Reads config keys from "Gemini:ApiKey" and "Gemini:GcpProjectId"/"Gemini:GcpRegion"/"Gemini:Model" if present.
builder.Services.AddSingleton<GeminiChatClient>(sp =>
{
    var cfg = sp.GetService<IConfiguration>();
    var apiKey = cfg?.GetValue<string>("GeminiChat:ApiKey");
    var projectId = cfg?["GeminiChat:GcpProjectId"];
    var region = cfg?["GeminiChat:GcpRegion"];
    var model = cfg?["GeminiChat:Model"];
    try
    {
        // The client's constructor handles null/empty apiKey by attempting Vertex fallback if projectId/region provided.
        var client = new GeminiChatClient(apiKey, model);
        return client;
    }
    catch (Exception ex)
    {
        // If the real Gemini client cannot be initialized (credentials missing), log and rethrow so developers see the error.
        var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("Startup");
        logger?.LogError(ex, "Failed to create SovereignGeminiClient. Set Gemini:ApiKey or GcpProject settings in configuration if you want real model access.");
        throw;
    }
});

// Register the ITokenCountingChatClient so consumers can depend on the interface.
builder.Services.AddSingleton<ITokenCountingChatClient>(sp => sp.GetRequiredService<GeminiChatClient>());

// Register Codex service
builder.Services.AddScoped<ICodexService, CodexService>();

// Register Summarizer service (wraps the existing SovereignGeminiClient)
builder.Services.AddSingleton<ISummarizer, GeminiSummarizer>();

// Register Weaver service
builder.Services.AddSingleton<IContextWeaver>(sp =>
{
    var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
    var summarizer = sp.GetRequiredService<ISummarizer>();
    var logger = sp.GetRequiredService<ILogger<ContextWeaver>>();
    var backgroundQueue = sp.GetRequiredService<IBackgroundTaskQueue>();
    return new ContextWeaver(scopeFactory, summarizer, logger, backgroundQueue);
});

// Register an HttpClient configured for the external MCP server.
// Read base address from configuration key "McpServer:BaseAddress" (e.g. "http://localhost:5150/")
builder.Services.AddHttpClient("McpServer", (sp, client) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var baseAddr = cfg["McpServer:BaseAddress"] ?? "http://localhost:5150/";
    client.BaseAddress = new Uri(baseAddr);
    client.Timeout = TimeSpan.FromSeconds(30); // tweak as needed
});

// Register tool execution policies (centralized)
builder.Services.AddToolExecutionPolicies(opts =>
{
    // optionally override defaults:
    // opts.Timeout = TimeSpan.FromSeconds(20);
    // opts.RetryCount = 1;
    // opts.BulkheadMaxParallelization = 4;
    // opts.BulkheadMaxQueuingActions = 8;
    // opts.CircuitExceptionsAllowedBeforeBreaking = 3;
    // opts.CircuitDuration = TimeSpan.FromSeconds(30);
});

// Register MCP service (WorkshopServer-side)
builder.Services.AddScoped<IMcpService, McpService>();

// Register Workshop Memory (Gemini embeddings + Chroma) on server
builder.Services.AddWorkshopMemory(builder.Configuration);

// Optional: configure Scalar global options (title shown in the UI)
builder.Services.Configure<ScalarOptions>(options =>
{
    options.Title = builder.Configuration["Scalar:Title"] ?? "Sovereign Workshop API";
});

var app = builder.Build();

// Redirect the app root and the old /swagger UI path to Scalar UI so launches open the new docs by default.
// This is intentionally unconditional so tooling that opens the root or /swagger will be forwarded.
app.MapGet("/", ctx =>
{
    ctx.Response.Redirect("/scalar/", permanent: false);
    return Task.CompletedTask;
});
app.MapGet("/swagger", ctx =>
{
    ctx.Response.Redirect("/scalar/", permanent: false);
    return Task.CompletedTask;
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    // Serve the generated OpenAPI JSON (so Scalar can consume it).
    // We intentionally do NOT call UseSwaggerUI() because Scalar will be the UI.
    app.UseSwagger(); // serves /swagger/v1/swagger.json

    // Map Scalar UI and point it at the Swashbuckle-generated JSON.
    // The AddDocument call's third parameter is the path to the OpenAPI JSON.
    // If you later change swagger route template, update that path accordingly.
    app.MapScalarApiReference(options =>
    {
        options.AddDocument("v1", "SovereignWorkshop API", "/swagger/v1/swagger.json");
    });
}
else
{
    // Optionally expose Scalar in non-dev behind auth if desired.
}


app.UseHttpsRedirection();

// Make sure CORS is applied before MapHub
app.UseCors("LocalDev");

var attachOpts = app.Services.GetService<AttachmentsOptions>();
if (attachOpts != null && attachOpts.ServeFilesFromStatic && Directory.Exists(attachOpts.BasePath))
{
    var fileProvider = new PhysicalFileProvider(attachOpts.BasePath);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fileProvider,
        RequestPath = "/Attachments"
    });
}

// Apply CORS at endpoint level as well (in addition to global UseCors) for clarity
app.MapControllers().RequireCors("LocalDev");

// Map the SignalR hub endpoint
app.MapHub<ChatHub>("/hubs/chat").RequireCors("LocalDev");

app.Run();