using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using Polly.CircuitBreaker;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.MCP;
using SovereignWorkshop.Server.Policies;

namespace SovereignWorkshop.Server.Services.MCP;

public enum McpTransportType
{
    Http,
    Stdio
}

public class McpService : IMcpService
{
    private readonly ILogger<McpService> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ToolExecutionPolicyProvider _policyProvider;
    private readonly IServiceProvider _serviceProvider;
    private readonly string _workspaceRoot;
    private readonly List<McpServerConfig> _mcpServers;
    private Dictionary<string, string> _toolToServer = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, McpTransportType> _toolToTransport = new(StringComparer.OrdinalIgnoreCase);

    // Standard MCP HTTP session state
    private readonly ConcurrentDictionary<string, string> _serverSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionSemaphores = new(StringComparer.OrdinalIgnoreCase);

    // Stdio transports keyed by server name
    private readonly ConcurrentDictionary<string, StdioMcpTransport> _stdioTransports = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions CaseInsensitiveOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions UnescapedOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public McpService(
        ILogger<McpService> logger,
        IHttpClientFactory httpFactory,
        ToolExecutionPolicyProvider policyProvider,
        IServiceProvider serviceProvider,
        IConfiguration cfg)
    {
        _logger = logger;
        _httpFactory = httpFactory;
        _policyProvider = policyProvider;
        _serviceProvider = serviceProvider;
        _workspaceRoot = cfg["WorkspaceRoot"] ?? Environment.CurrentDirectory;

        _mcpServers = new List<McpServerConfig>();
        var servers = cfg.GetSection("McpServers").Get<List<McpServerConfig>>() ?? new List<McpServerConfig>();
        if (servers.Any())
        {
            foreach (var s in servers)
            {
                if (!string.IsNullOrWhiteSpace(s.BaseAddress) || s.Transport == McpTransportType.Stdio)
                    _mcpServers.Add(s with { BaseAddress = !string.IsNullOrWhiteSpace(s.BaseAddress) ? s.BaseAddress.TrimEnd('/') + "/" : s.BaseAddress });
            }
        }
        else
        {
            var single = cfg["McpServer:BaseAddress"];
            if (!string.IsNullOrWhiteSpace(single))
                _mcpServers.Add(new McpServerConfig { Name = "Default", BaseAddress = single.TrimEnd('/') + "/", Transport = McpTransportType.Http });
        }

        if (!_mcpServers.Any())
        {
            _mcpServers.Add(new McpServerConfig { Name = "Default", BaseAddress = "http://localhost:5150/", Transport = McpTransportType.Http });
        }
    }

    private HttpClient CreateClientForAddress(string baseAddr)
    {
        var client = _httpFactory.CreateClient();
        client.BaseAddress = new Uri(baseAddr);
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        client.DefaultRequestHeaders.TryAddWithoutValidation("MCP-Protocol-Version", "2025-11-25");
        return client;
    }

    private void EnsureSessionIdHeader(HttpClient client, string sessionId)
    {
        if (!client.DefaultRequestHeaders.Contains("Mcp-Session-Id"))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }
    }

    private string ExtractJsonRpcResponse(string body, string contentType, string requestId)
    {
        if (string.IsNullOrEmpty(contentType) || !contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            return body;
        }

        var lines = body.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var dataPayload = line.Substring(5).Trim();
                if (string.IsNullOrEmpty(dataPayload)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(dataPayload);
                    if (doc.RootElement.TryGetProperty("id", out var idProp))
                    {
                        var idValue = idProp.ValueKind switch
                        {
                            JsonValueKind.String => idProp.GetString(),
                            JsonValueKind.Number => idProp.GetInt64().ToString(),
                            _ => null
                        };

                        if (idValue == requestId)
                        {
                            return dataPayload;
                        }
                    }
                }
                catch
                {
                }
            }
        }

        return body;
    }

    public async Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default)
    {
        var merged = new Dictionary<string, ToolInfo>(StringComparer.OrdinalIgnoreCase);
        var localToolToServer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var localToolToTransport = new Dictionary<string, McpTransportType>(StringComparer.OrdinalIgnoreCase);

        foreach (var server in _mcpServers)
        {
            try
            {
                List<ToolInfo> tools;

                if (server.Transport == McpTransportType.Stdio)
                {
                    tools = await FetchStdioToolsAsync(server, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var client = CreateClientForAddress(server.BaseAddress);
                    tools = await FetchStandardMcpToolsAsync(client, server, cancellationToken).ConfigureAwait(false);
                }

                if (tools == null || tools.Count == 0) continue;

                foreach (var t in tools)
                {
                    var effectiveCategory = !string.IsNullOrWhiteSpace(t.Category)
                        ? t.Category
                        : (server.DefaultCategories?.FirstOrDefault() ?? "external");

                    var enriched = t with
                    {
                        Category = effectiveCategory,
                        SourceServer = server.Name
                    };

                    if (!merged.ContainsKey(enriched.Name))
                    {
                        merged[enriched.Name] = enriched;
                        localToolToServer[enriched.Name] = server.Name;
                        localToolToTransport[enriched.Name] = server.Transport;
                    }
                }
            }
            catch (BrokenCircuitException<string>)
            {
                _logger.LogWarning("Tool listing blocked by circuit breaker for MCP at {Name}; trying next.", server.Name);
                continue;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch tools from MCP '{Name}'; trying next.", server.Name);
                continue;
            }
        }

        if (merged.Count == 0)
        {
            _logger.LogWarning("All configured MCP servers failed to list tools; returning empty list.");
        }

        _toolToServer = localToolToServer;
        _toolToTransport = localToolToTransport;

        _logger.LogInformation("McpService: tool routing map updated. {ToolCount} tools registered.",
            localToolToServer.Count);

        return merged.Values.ToList();
    }

    async Task<List<ToolInfo>> FetchStdioToolsAsync(McpServerConfig server, CancellationToken ct)
    {
        var transport = await GetOrCreateStdioTransportAsync(server).ConfigureAwait(false);
        await transport.InitializeAsync(ct).ConfigureAwait(false);
        return await transport.GetToolsAsync(ct).ConfigureAwait(false);
    }

    Task<StdioMcpTransport> GetOrCreateStdioTransportAsync(McpServerConfig server)
    {
        return Task.FromResult(_stdioTransports.GetOrAdd(server.Name, name =>
        {
            var transportLogger = _serviceProvider.GetRequiredService<ILogger<StdioMcpTransport>>();
            return new StdioMcpTransport(
                transportLogger,
                name,
                server.ExecutablePath ?? "dotnet",
                server.Args ?? Array.Empty<string>(),
                _workspaceRoot,
                server.RequestTimeoutMs ?? 30000);
        }));
    }

    async Task<string> GetOrCreateSessionAsync(HttpClient client, McpServerConfig server, CancellationToken ct)
    {
        if (_serverSessions.TryGetValue(server.Name, out var existingSessionId))
        {
            return existingSessionId;
        }

        var semaphore = _sessionSemaphores.GetOrAdd(server.Name, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_serverSessions.TryGetValue(server.Name, out var doubleCheckSessionId))
            {
                return doubleCheckSessionId;
            }

            var path = server.BaseAddress.Contains("/mcp", StringComparison.OrdinalIgnoreCase) ? "" : "mcp";

            _logger.LogInformation("Initializing stateful MCP handshake with {Name} at {BaseAddr}...", server.Name, server.BaseAddress);

            var initPayload = new
            {
                jsonrpc = "2.0",
                id = "init-1",
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-11-25",
                    capabilities = new { },
                    clientInfo = new
                    {
                        name = "SovereignClient",
                        version = "1.0.0"
                    }
                }
            };

            var initResp = await client.PostAsJsonAsync(path, initPayload, cancellationToken: ct).ConfigureAwait(false);
            if (!initResp.IsSuccessStatusCode)
            {
                var errBody = await initResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw new InvalidOperationException($"MCP initialize handshaking failed for {server.Name}: {initResp.StatusCode} - {errBody}");
            }

            if (!initResp.Headers.TryGetValues("Mcp-Session-Id", out var values) || !values.Any())
            {
                throw new InvalidOperationException($"Standard MCP server {server.Name} did not return the mandatory 'Mcp-Session-Id' header during initialization.");
            }

            var sessionId = values.First();
            EnsureSessionIdHeader(client, sessionId);

            var initializedPayload = new
            {
                jsonrpc = "2.0",
                method = "notifications/initialized"
            };

            var initializedResp = await client.PostAsJsonAsync(path, initializedPayload, cancellationToken: ct).ConfigureAwait(false);
            initializedResp.EnsureSuccessStatusCode();

            _serverSessions[server.Name] = sessionId;
            _logger.LogInformation("Successfully established stateful MCP session {SessionId} with server {Name}.", sessionId, server.Name);

            return sessionId;
        }
        finally
        {
            semaphore.Release();
        }
    }

    async Task<List<ToolInfo>> FetchStandardMcpToolsAsync(HttpClient client, McpServerConfig server, CancellationToken ct)
    {
        try
        {
            var sessionId = await GetOrCreateSessionAsync(client, server, ct).ConfigureAwait(false);
            EnsureSessionIdHeader(client, sessionId);

            var path = server.BaseAddress.Contains("/mcp", StringComparison.OrdinalIgnoreCase) ? "" : "mcp";
            const string requestId = "1";

            var json = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ctoken =>
            {
                var payload = new { jsonrpc = "2.0", method = "tools/list", id = requestId };
                var resp = await client.PostAsJsonAsync(path, payload, cancellationToken: ctoken).ConfigureAwait(false);

                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound || resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    _serverSessions.TryRemove(server.Name, out _);
                }

                resp.EnsureSuccessStatusCode();
                var rawBody = await resp.Content.ReadAsStringAsync(ctoken).ConfigureAwait(false);
                var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";

                return ExtractJsonRpcResponse(rawBody, contentType, requestId);
            }, ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result))
            {
                _logger.LogWarning("Standard MCP tools/list response from {Name} had no 'result' property.", server.Name);
                return new List<ToolInfo>();
            }

            var toolsArray = result.GetProperty("tools");
            var tools = new List<ToolInfo>();

            foreach (var element in toolsArray.EnumerateArray())
            {
                var name = element.GetProperty("name").GetString() ?? "";
                var description = element.GetProperty("description").GetString() ?? "";

                InputSchema? inputSchema = null;
                if (element.TryGetProperty("inputSchema", out var schemaElem))
                {
                    inputSchema = JsonSerializer.Deserialize<InputSchema>(schemaElem.GetRawText(), CaseInsensitiveOptions);
                }

                var category = element.TryGetProperty("category", out var catElem) ? catElem.GetString() ?? "general" : "general";
                tools.Add(new ToolInfo(name, description, inputSchema, category, server.Name));
            }

            return tools;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch standard MCP tools from {Name} at {BaseAddr}.", server.Name, server.BaseAddress);
            throw;
        }
    }

    public async Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default)
    {
        if (_toolToServer.TryGetValue(toolName, out var serverName))
        {
            if (_toolToTransport.TryGetValue(toolName, out var transportType))
            {
                var owningServer = _mcpServers.FirstOrDefault(s => s.Name == serverName);
                if (owningServer == null)
                {
                    _logger.LogError("Tool {ToolName} maps to server '{ServerName}' but no matching config found.", toolName, serverName);
                    return JsonSerializer.Serialize(new { ok = false, error = $"Tool '{toolName}' server config not found." }, UnescapedOptions);
                }

                var result = await TryExecuteOnServer(toolName, payloadJson, owningServer, transportType, true, cancellationToken).ConfigureAwait(false);
                return result ?? JsonSerializer.Serialize(new { ok = false, error = $"Tool '{toolName}' execution failed on server '{owningServer.Name}'." }, UnescapedOptions);
            }
        }

        _logger.LogWarning("Tool {ToolName} is not registered in any MCP server (routing map size: {MapSize}).", toolName, _toolToServer.Count);
        return JsonSerializer.Serialize(new { ok = false, error = $"Tool '{toolName}' is not registered." }, UnescapedOptions);
    }

    async Task<string?> TryExecuteOnServer(string toolName, string payloadJson, McpServerConfig server, McpTransportType transport, bool isOwningServer, CancellationToken ct)
    {
        try
        {
            return transport switch
            {
                McpTransportType.Stdio => await ExecuteStdioToolAsync(toolName, payloadJson, server, ct).ConfigureAwait(false),
                McpTransportType.Http => await ExecuteStandardMcpToolAsync(toolName, payloadJson, server, ct).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unknown transport type: {transport}")
            };
        }
        catch (BrokenCircuitException<string>)
        {
            if (isOwningServer)
            {
                _logger.LogWarning("Tool execution blocked by circuit breaker for MCP at {Name}.", server.Name);
                return JsonSerializer.Serialize(new { ok = false, error = $"Circuit breaker open for server '{server.Name}'." }, UnescapedOptions);
            }
            _logger.LogWarning("Tool execution blocked by circuit breaker for MCP at {Name}; trying next.", server.Name);
            return null;
        }
        catch (Exception ex)
        {
            if (isOwningServer)
            {
                _logger.LogError(ex, "Failed to execute tool {ToolName} on owning MCP server {Name}.", toolName, server.Name);
                return JsonSerializer.Serialize(new { ok = false, error = $"Tool execution failed on server '{server.Name}': {ex.Message}" }, UnescapedOptions);
            }
            _logger.LogWarning(ex, "Failed to execute tool {ToolName} on MCP at {Name}; trying next.", toolName, server.Name);
            return null;
        }
    }

    async Task<string?> ExecuteStdioToolAsync(string toolName, string payloadJson, McpServerConfig server, CancellationToken ct)
    {
        var transport = _stdioTransports.GetValueOrDefault(server.Name);
        if (transport == null)
        {
            _logger.LogWarning("Stdio transport for '{Name}' is not available.", server.Name);
            return JsonSerializer.Serialize(new { ok = false, error = $"Stdio transport for '{server.Name}' is not available." }, UnescapedOptions);
        }

        await transport.InitializeAsync(ct).ConfigureAwait(false);
        return await transport.CallToolAsync(toolName, payloadJson, ct).ConfigureAwait(false);
    }

    async Task<string?> ExecuteStandardMcpToolAsync(string toolName, string payloadJson, McpServerConfig server, CancellationToken ct)
    {
        var client = CreateClientForAddress(server.BaseAddress);
        var sessionId = await GetOrCreateSessionAsync(client, server, ct).ConfigureAwait(false);
        EnsureSessionIdHeader(client, sessionId);

        JsonElement argumentsObj;
        try
        {
            argumentsObj = JsonSerializer.Deserialize<JsonElement>(payloadJson);

            if (argumentsObj.ValueKind != JsonValueKind.Object)
            {
                _logger.LogWarning("Expected JSON Object for standard MCP payload, received {ValueKind}. Defaulting to empty object.", argumentsObj.ValueKind);
                argumentsObj = JsonDocument.Parse("{}").RootElement;
            }
        }
        catch
        {
            argumentsObj = JsonDocument.Parse("{}").RootElement;
        }

        var requestId = Guid.NewGuid().ToString("N");
        var commandPayload = new
        {
            jsonrpc = "2.0",
            method = "tools/call",
            @params = new
            {
                name = toolName,
                arguments = argumentsObj
            },
            id = requestId
        };

        var path = server.BaseAddress.Contains("/mcp", StringComparison.OrdinalIgnoreCase) ? "" : "mcp";

        var respText = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ctoken =>
        {
            var resp = await client.PostAsJsonAsync(path, commandPayload, cancellationToken: ctoken).ConfigureAwait(false);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound || resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                _serverSessions.TryRemove(server.Name, out _);
            }

            var rawBody = await resp.Content.ReadAsStringAsync(ctoken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Standard MCP tool execution at {BaseAddr} returned {Status}: {Body}", server.BaseAddress, resp.StatusCode, rawBody);
                throw new InvalidOperationException($"Standard MCP tool execution failed at {server.BaseAddress} with status {resp.StatusCode}");
            }

            var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";
            return ExtractJsonRpcResponse(rawBody, contentType, requestId);
        }, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(respText);

        if (doc.RootElement.TryGetProperty("error", out var errorElement))
        {
            var errorMessage = errorElement.TryGetProperty("message", out var msgProp)
                ? msgProp.GetString()
                : "Unknown JSON-RPC error";

            _logger.LogWarning("Standard MCP tool execution error from {Name}: {Error}", server.Name, errorMessage);
            return JsonSerializer.Serialize(new { ok = false, error = errorMessage }, UnescapedOptions);
        }

        if (!doc.RootElement.TryGetProperty("result", out var result))
        {
            _logger.LogWarning("Standard MCP tool execution response from {Name} had no 'result' property.", server.Name);
            return JsonSerializer.Serialize(new { ok = false, error = "Malformed response from server" }, UnescapedOptions);
        }

        var contentArray = result.GetProperty("content");
        var sb = new StringBuilder();

        foreach (var block in contentArray.EnumerateArray())
        {
            if (block.TryGetProperty("text", out var textProp))
            {
                sb.AppendLine(textProp.GetString());
            }
        }

        return sb.ToString();
    }

    private record McpServerConfig
    {
        public string Name { get; init; } = string.Empty;
        public string BaseAddress { get; init; } = string.Empty;
        public string[]? DefaultCategories { get; init; } = null;
        public McpTransportType Transport { get; init; } = McpTransportType.Http;
        public string? ExecutablePath { get; init; } = null;
        public string[]? Args { get; init; } = null;
        public int? RequestTimeoutMs { get; init; } = null;
    }
}
