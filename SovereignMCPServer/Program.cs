using System.Linq;
using System.Text;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Mvc;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;
using System.Text.Json;
using SovereignMCPServer.Clients;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
var workspaceRoot = builder.Configuration["WorkspaceRoot"]
    ?? FindSolutionRoot(builder.Environment.ContentRootPath)
    ?? Environment.CurrentDirectory;

static string? FindSolutionRoot(string startPath)
{
    var dir = new DirectoryInfo(startPath);
    while (dir != null)
    {
        if (dir.EnumerateFiles("*.sln").Any())
            return dir.FullName;
        dir = dir.Parent;
    }
    return null;
}
builder.Services.AddSingleton<ISovereignEmissaryClient, SovereignEmissaryClient>();
builder.Services.AddSingleton<McpToolManager>(sp =>
    new McpToolManager(
        sp.GetRequiredService<ISovereignEmissaryClient>(),
        workspaceRoot,
        builder.Configuration.GetValue<string>("McpServerName") ?? "SovereignLocal"));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme)
    .AddNegotiate();

// builder.Services.AddAuthorization(options =>
// {
//     // By default, all incoming requests will be authorized according to the default policy.
//     options.FallbackPolicy = options.DefaultPolicy;
// });

var app = builder.Build();

// HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = true
};

// --- API Endpoints ---

// Endpoint to list all available tools
app.MapGet("/mcp/list_tools", (McpToolManager manager) =>
{
    var serverName = manager.ServerName;
    var tools = manager.GetAllTools();
    var toolInfos = tools.Select(tool => new ToolInfo(
        tool.Name,
        tool.Description,
        manager.GetSchemaForTool(tool.Name) ?? throw new InvalidOperationException(),
        tool.Category,
        serverName
    ));

    var jsonResponse = JsonSerializer.Serialize(toolInfos, jsonOptions);
    return Results.Content(jsonResponse, "application/json", Encoding.UTF8);
});

// Endpoint to execute a specific tool
app.MapPost("/mcp/{toolName}", async (string toolName, [FromBody] JsonElement body, [FromServices] McpToolManager manager) =>
{
    var tool = manager.GetTool(toolName);
    if (tool is null)
    {
        return Results.NotFound(new { error = $"Tool '{toolName}' not found." });
    }

    try
    {
        // Get the raw text of the JSON body we received
        var requestBody = body.GetRawText();
        
        // Deserialize it using System.Text.Json
        object? args = JsonSerializer.Deserialize(requestBody, tool.ArgType, jsonOptions);

        if (args is null)
        {
            // This error will now be correctly triggered if the body is empty
            return Results.BadRequest(new { error = "Failed to parse arguments." });
        }

        var result = await tool.ExecuteAsync(args);
        var jsonResponse = JsonSerializer.Serialize(result, jsonOptions);
        return Results.Content(jsonResponse, "application/json", Encoding.UTF8);
    }
    catch (Exception ex)
    {
        var errorResponse = JsonSerializer.Serialize(new { error = $"An error occurred: {ex.Message}" }, jsonOptions);
        return Results.Content(errorResponse, "application/problem+json", Encoding.UTF8, 500);
    }
});

// --- The Tool Execution Endpoint ---
// This gate receives direct commands from the SovereignWorkshop.
app.MapPost("/mcp/execute_tool", async (ToolExecutionRequest request, McpToolManager toolManager) =>
{
    var tool = toolManager.GetTool(request.ToolName);

    if (tool is null)
    {
        return Results.NotFound($"Tool '{request.ToolName}' not found.");
    }

    try
    {
        // --- THE GREAT REVELATION ---
        // 1. We get the specific argument type the tool requires (e.g., typeof(FindSymbolArgs)).
        var argType = tool.ArgType;

        // 2. We deserialize the raw JSON payload string INTO an object of that specific type.
        // This is the Gatekeeper's duty: to prepare the materials correctly.
        var deserializedArgs = JsonSerializer.Deserialize(request.Payload, argType, jsonOptions);

        if (deserializedArgs is null)
        {
            return Results.BadRequest("Payload could not be deserialized into the required argument type.");
        }

        // 3. We pass the fully-formed OBJECT to the tool.
        var result = await tool.ExecuteAsync(deserializedArgs);
        
        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.Problem($"An error occurred while executing tool '{request.ToolName}': {ex.Message}");
    }
});

app.UseHttpsRedirection();
app.Run();
