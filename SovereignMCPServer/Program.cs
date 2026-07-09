using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SovereignMCPServer;
using SovereignMCPServer.Clients;
using SovereignMCPServer.Services;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

var loggerFactory = LoggerFactory.Create(builder =>
    builder.AddProvider(new StdErrLoggerProvider()).SetMinimumLevel(LogLevel.Information));
var logger = loggerFactory.CreateLogger<Program>();

logger.LogInformation("SovereignMCPServer starting (stdio transport)...");

string[] cmdArgs = Environment.GetCommandLineArgs();
string workspaceRoot = Environment.GetEnvironmentVariable("WORKSPACE_ROOT")
                       ?? FindSolutionRoot(AppContext.BaseDirectory)
                       ?? Environment.CurrentDirectory;
string? serverUrl = null;
string defaultProjectName = "Sovereign Workshop";

for (int i = 1; i < cmdArgs.Length; i++)
{
    if ((cmdArgs[i] == "--workspace-root" || cmdArgs[i] == "-w") && i + 1 < cmdArgs.Length)
    {
        workspaceRoot = cmdArgs[i + 1];
        i++;
    }
    else if (cmdArgs[i] == "--server-url" && i + 1 < cmdArgs.Length)
    {
        serverUrl = cmdArgs[i + 1];
        i++;
    }
    else if (cmdArgs[i] == "--default-project-name" && i + 1 < cmdArgs.Length)
    {
        defaultProjectName = cmdArgs[i + 1];
        i++;
    }
}

var emissaryClient = new SovereignEmissaryClient(loggerFactory.CreateLogger<SovereignEmissaryClient>());
var toolManager = new McpToolManager(emissaryClient, workspaceRoot, "SovereignLocal", serverUrl, defaultProjectName);

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = false
};

logger.LogInformation("SovereignMCPServer ready. {ToolCount} tools registered.", toolManager.GetAllTools().Count());

try
{
    await RunStdioLoopAsync(CancellationToken.None);
}
catch (OperationCanceledException)
{
    logger.LogInformation("Stdio loop cancelled.");
}
catch (Exception ex)
{
    logger.LogError(ex, "Stdio loop terminated with error.");
}
finally
{
    loggerFactory.Dispose();
}

async Task RunStdioLoopAsync(CancellationToken ct)
{
    var inputStream = Console.OpenStandardInput();
    var outputStream = Console.OpenStandardOutput();

    var utf8NoBom = new UTF8Encoding(false);

    using var reader = new StreamReader(inputStream, utf8NoBom, leaveOpen: true);
    using var writer = new StreamWriter(outputStream, utf8NoBom, leaveOpen: true)
    {
        NewLine = "\n"
    };

    while (!ct.IsCancellationRequested)
    {
        var line = await reader.ReadLineAsync(ct);
        if (line == null) break;

        line = line.Trim();
        
        // Strip the UTF-8 BOM formatting character if it leaked into the string
        if (line.StartsWith('\uFEFF'))
        {
            line = line.Substring(1);
        }

        if (string.IsNullOrEmpty(line)) continue;

        try
        {
            await HandleMessageAsync(line, writer, ct);
            await writer.FlushAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error handling message: {Line}", line);
        }
    }
}

async Task HandleMessageAsync(string jsonLine, StreamWriter writer, CancellationToken ct)
{
    using var doc = JsonDocument.Parse(jsonLine);
    var root = doc.RootElement;

    if (!root.TryGetProperty("jsonrpc", out var rpcVer) || rpcVer.GetString() != "2.0")
    {
        logger.LogWarning("Invalid or missing jsonrpc version in message.");
        return;
    }

    long? requestId = null;
    if (root.TryGetProperty("id", out var idElem))
    {
        requestId = idElem.ValueKind switch
        {
            JsonValueKind.Number => idElem.GetInt64(),
            JsonValueKind.String => long.TryParse(idElem.GetString(), out var parsed) ? parsed : null,
            _ => null
        };
    }

    if (!root.TryGetProperty("method", out var methodElem))
    {
        if (requestId.HasValue)
        {
            await WriteErrorResponseAsync(writer, requestId.Value, "Missing method", -32600, ct);
        }
        return;
    }

    string method = methodElem.GetString()!;
    JsonElement? paramsElem = root.TryGetProperty("params", out var p) ? p : null;

    logger.LogDebug("Received request: method={Method}, id={Id}", method, requestId);

    try
    {
        switch (method)
        {
            case "initialize":
                await WriteJsonResponseAsync(writer, requestId, new
                {
                    protocolVersion = "2025-11-25",
                    capabilities = new { tools = new {} },
                    serverInfo = new
                    {
                        name = "SovereignMCPServer",
                        version = "1.0.0"
                    }
                }, ct);
                break;

            case "notifications/initialized":
                logger.LogInformation("Client initialized.");
                break;

            case "tools/list":
                var tools = toolManager.GetAllTools().Select(tool => new
                {
                    name = tool.Name,
                    description = tool.Description,
                    inputSchema = toolManager.GetSchemaForTool(tool.Name),
                    category = tool.Category
                }).ToList();

                await WriteJsonResponseAsync(writer, requestId, new { tools }, ct);
                break;

            case "tools/call":
                if (paramsElem == null)
                {
                    await WriteErrorResponseAsync(writer, requestId.Value, "Missing params", -32600, ct);
                    return;
                }

                if (!paramsElem.Value.TryGetProperty("name", out var toolNameElem))
                {
                    await WriteErrorResponseAsync(writer, requestId.Value, "Missing tool name", -32600, ct);
                    return;
                }

                string toolName = toolNameElem.GetString()!;
                var tool = toolManager.GetTool(toolName);

                if (tool == null)
                {
                    await WriteMcpErrorContentAsync(writer, requestId.Value, $"Tool '{toolName}' not found.", ct);
                    return;
                }

                JsonElement? argsJson = paramsElem.Value.TryGetProperty("arguments", out var args) ? args : null;
                string rawArgs = argsJson?.GetRawText() ?? "{}";

                try
                {
                    object? deserializedArgs = JsonSerializer.Deserialize(rawArgs, tool.ArgType, jsonOptions);
                    if (deserializedArgs == null)
                    {
                        await WriteMcpErrorContentAsync(writer, requestId.Value, $"Failed to parse arguments for tool '{toolName}'.", ct);
                        return;
                    }

                    var result = await tool.ExecuteAsync(deserializedArgs);
                    await WriteMcpContentResultAsync(writer, requestId.Value, result, ct);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Tool '{ToolName}' execution failed.", toolName);
                    await WriteMcpErrorContentAsync(writer, requestId.Value, $"Tool execution error: {ex.Message}", ct);
                }
                break;

            case "ping":
                await WriteJsonResponseAsync(writer, requestId, new { }, ct);
                break;

            default:
                await WriteErrorResponseAsync(writer, requestId.Value, $"Method not found: {method}", -32601, ct);
                break;
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Unhandled error processing method {Method}", method);
        if (requestId.HasValue)
        {
            await WriteErrorResponseAsync(writer, requestId.Value, $"Internal error: {ex.Message}", -32603, ct);
        }
    }
}

async Task WriteJsonResponseAsync(StreamWriter writer, long? id, object result, CancellationToken ct)
{
    object envelope;
    if (id.HasValue)
    {
        envelope = new { jsonrpc = "2.0", id = id.Value, result };
    }
    else
    {
        envelope = new { jsonrpc = "2.0", result };
    }

    string json = JsonSerializer.Serialize(envelope, jsonOptions);
    await writer.WriteLineAsync(json.AsMemory(0, json.Length), ct);
}

async Task WriteErrorResponseAsync(StreamWriter writer, long id, string errorMessage, int code, CancellationToken ct)
{
    var envelope = new
    {
        jsonrpc = "2.0",
        id = id,
        error = new { code, message = errorMessage }
    };

    string json = JsonSerializer.Serialize(envelope, jsonOptions);
    await writer.WriteLineAsync(json.AsMemory(0, json.Length), ct);
}

async Task WriteMcpErrorContentAsync(StreamWriter writer, long id, string errorMessage, CancellationToken ct)
{
    var envelope = new
    {
        jsonrpc = "2.0",
        id = id,
        result = new
        {
            content = new[]
            {
                new { type = "text", text = errorMessage }
            },
            isError = true
        }
    };

    string json = JsonSerializer.Serialize(envelope, jsonOptions);
    await writer.WriteLineAsync(json.AsMemory(0, json.Length), ct);
}

async Task WriteMcpContentResultAsync(StreamWriter writer, long id, object result, CancellationToken ct)
{
    string resultJson = JsonSerializer.Serialize(result, jsonOptions);

    var envelope = new
    {
        jsonrpc = "2.0",
        id = id,
        result = new
        {
            content = new[]
            {
                new { type = "text", text = resultJson }
            }
        }
    };

    string json = JsonSerializer.Serialize(envelope, jsonOptions);
    await writer.WriteLineAsync(json.AsMemory(0, json.Length), ct);
}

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

namespace SovereignMCPServer
{
    /// <summary>
    /// Simple ILoggerProvider that writes exclusively to Console.Error (stderr)
    /// so it never corrupts the stdout JSON-RPC stream.
    /// </summary>
    class StdErrLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
            => new StdErrLogger(categoryName);

        public void Dispose() { }
    }

    class StdErrLogger : ILogger
    {
        readonly string _categoryName;

        public StdErrLogger(string categoryName)
        {
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;

            var prefix = logLevel switch
            {
                LogLevel.Trace => "TRACE",
                LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO",
                LogLevel.Warning => "WARN",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "CRITICAL",
                _ => "UNKNOWN"
            };

            var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fffZ");
            var message = $"[{timestamp}] [{prefix}] [{_categoryName}] {formatter(state, exception)}";

            if (exception != null)
            {
                message += $"\n{exception}";
            }

            Console.Error.WriteLine(message);
            Console.Error.Flush();
        }
    }
}