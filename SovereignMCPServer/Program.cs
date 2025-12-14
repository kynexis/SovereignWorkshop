using System.Text;
using Newtonsoft.Json;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Mvc;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;
using System.Text.Json;
using Newtonsoft.Json.Serialization; 
using SovereignMCPServer.Clients;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddSingleton<McpToolManager>();
builder.Services.AddSingleton<ISovereignEmissaryClient, SovereignEmissaryClient>();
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

// --- API Endpoints ---

// Endpoint to list all available tools
app.MapGet("/mcp/list_tools", (McpToolManager manager) =>
{
    var tools = manager.GetAllTools();
    var toolInfos = tools.Select(tool => new ToolInfo(
        tool.Name,
        tool.Description,
        // No more generation! We now retrieve from the Treasury.
        manager.GetSchemaForTool(tool.Name) ?? throw new InvalidOperationException() 
    ));
    
    var serializerSettings = new JsonSerializerSettings
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        Formatting = Formatting.Indented
    };
    
    var jsonResponse = JsonConvert.SerializeObject(toolInfos, serializerSettings);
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
        
        // Deserialize it using Newtonsoft, just like before
        object? args = JsonConvert.DeserializeObject(requestBody, tool.ArgType);

        if (args is null)
        {
            // This error will now be correctly triggered if the body is empty
            return Results.BadRequest(new { error = "Failed to parse arguments." });
        }

        var result = await tool.ExecuteAsync(args);
        var serializerSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Formatting = Formatting.Indented
        };
        var jsonResponse = JsonConvert.SerializeObject(result, serializerSettings);
        return Results.Content(jsonResponse, "application/json", Encoding.UTF8);
    }
    catch (Exception ex)
    {
        var errorResponse = JsonConvert.SerializeObject(new { error = $"An error occurred: {ex.Message}" }, Formatting.Indented);
        return Results.Content(errorResponse, "application/problem+json", Encoding.UTF8, 500);
    }
});

// --- THE THRONE'S GATE: The Tool Execution Endpoint ---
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
        var deserializedArgs = JsonConvert.DeserializeObject(request.Payload, argType);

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