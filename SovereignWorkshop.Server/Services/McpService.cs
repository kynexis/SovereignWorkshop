using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Polly.CircuitBreaker;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.MCP;
using SovereignWorkshop.Server.Policies;

namespace SovereignWorkshop.Server.Services;

//TODO: Check for legacy code related to individual tools after changing to a category system. (ToolRegistryService)

public class McpService : IMcpService
{
    private readonly ILogger<McpService> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ToolExecutionPolicyProvider _policyProvider;
    private readonly List<McpServerConfig> _mcpServers;
    private Dictionary<string, string> _toolToServer = new(StringComparer.OrdinalIgnoreCase);

    // Thread-safe stateful session and semaphore cache
    private readonly ConcurrentDictionary<string, string> _serverSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionSemaphores = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions CaseInsensitiveOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public McpService(ILogger<McpService> logger, IHttpClientFactory httpFactory, ToolExecutionPolicyProvider policyProvider, IConfiguration cfg)
    {
        _logger = logger;
        _httpFactory = httpFactory;
        _policyProvider = policyProvider;

        // Read configured MCP servers (array), fallback to single McpServer:BaseAddress for compatibility
        _mcpServers = new List<McpServerConfig>();
        var servers = cfg.GetSection("McpServers").Get<List<McpServerConfig>>() ?? new List<McpServerConfig>();
        if (servers.Any())
        {
            foreach (var s in servers)
            {
                if (!string.IsNullOrWhiteSpace(s.BaseAddress))
                    _mcpServers.Add(s with { BaseAddress = s.BaseAddress.TrimEnd('/') + "/" });
            }
        }
        else
        {
            var single = cfg["McpServer:BaseAddress"];
            if (!string.IsNullOrWhiteSpace(single))
                _mcpServers.Add(new McpServerConfig { Name = "Default", BaseAddress = single.TrimEnd('/') + "/" });
        }
        if (!_mcpServers.Any())
        {
            _mcpServers.Add(new McpServerConfig { Name = "Default", BaseAddress = "http://localhost:5150/" });
        }
    }

    private HttpClient CreateClientForAddress(string baseAddr, bool isStandardMcp = false)
    {
        var client = _httpFactory.CreateClient();
        client.BaseAddress = new Uri(baseAddr);
        client.Timeout = TimeSpan.FromSeconds(30);

        if (isStandardMcp)
        {
            // Per the MCP Streamable HTTP specification, clients MUST provide the negotiation headers.
            // Failing to include these causes compliant servers to reject with 406 or 400 errors.
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            client.DefaultRequestHeaders.TryAddWithoutValidation("MCP-Protocol-Version", "2025-11-25");
        }

        return client;
    }

    private void EnsureSessionIdHeader(HttpClient client, string sessionId)
    {
        if (!client.DefaultRequestHeaders.Contains("Mcp-Session-Id"))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }
    }

    /// <summary>
    /// Parses responses returned by compliant standard MCP Streamable HTTP servers.
    /// If Content-Type is 'text/event-stream', parses out the specific SSE 'data' block
    /// matching our request ID. Otherwise, returns raw JSON body directly.
    /// </summary>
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
                    // Ignore malformed intermediate or progress notification blocks safely
                }
            }
        }

        return body;
    }

    public async Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default)
    {
        var merged = new Dictionary<string, ToolInfo>(StringComparer.OrdinalIgnoreCase);
        var localToolToServer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var server in _mcpServers)
        {
            try
            {
                var client = CreateClientForAddress(server.BaseAddress, server.IsStandardMcp);

                List<ToolInfo> tools;
                if (server.IsStandardMcp)
                {
                    tools = await FetchStandardMcpToolsAsync(client, server, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var json = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ct =>
                    {
                        var resp = await client.GetAsync("mcp/list_tools", ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();
                        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }, cancellationToken).ConfigureAwait(false);

                    tools = JsonSerializer.Deserialize<List<ToolInfo>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }

                if (tools == null || tools.Count == 0) continue;

                foreach (var t in tools)
                {
                    // Apply server-level default category if tool category is still default
                    var effectiveCategory = !string.IsNullOrWhiteSpace(t.Category) && t.Category != "general"
                        ? t.Category
                        : (server.DefaultCategories?.FirstOrDefault() ?? t.Category);

                    // Enrich with source server name
                    var enriched = t with
                    {
                        Category = effectiveCategory,
                        SourceServer = server.Name
                    };

                    // Merge by name, prefer earlier configured server
                    if (!merged.ContainsKey(enriched.Name))
                    {
                        merged[enriched.Name] = enriched;
                        localToolToServer[enriched.Name] = server.BaseAddress;
                    }
                }
            }
            catch (BrokenCircuitException<string>)
            {
                _logger.LogWarning("Tool listing blocked by circuit breaker for MCP at {BaseAddr}; trying next.", server.BaseAddress);
                continue;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch tools from MCP at {BaseAddr}; trying next.", server.BaseAddress);
                continue;
            }
        }

        if (merged.Count == 0)
        {
            _logger.LogWarning("All configured MCP servers failed to list tools; returning empty list.");
        }

        // Atomic swap — thread-safe, no locking needed
        _toolToServer = localToolToServer;

        _logger.LogInformation("McpService: tool routing map updated. {ToolCount} tools registered.",
            localToolToServer.Count);

        return merged.Values.ToList();
    }

    async Task<string> GetOrCreateSessionAsync(HttpClient client, McpServerConfig server, CancellationToken ct)
    {
        if (_serverSessions.TryGetValue(server.BaseAddress, out var existingSessionId))
        {
            return existingSessionId;
        }

        var semaphore = _sessionSemaphores.GetOrAdd(server.BaseAddress, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Double-check lock pattern
            if (_serverSessions.TryGetValue(server.BaseAddress, out var doubleCheckSessionId))
            {
                return doubleCheckSessionId;
            }

            var path = server.BaseAddress.Contains("/mcp", StringComparison.OrdinalIgnoreCase) ? "" : "mcp";

            _logger.LogInformation("Initializing stateful MCP handshake with {Name} at {BaseAddr}...", server.Name, server.BaseAddress);

            // 1. Send 'initialize' request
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

            // Append session header defensively
            EnsureSessionIdHeader(client, sessionId);

            // 2. Send mandatory 'notifications/initialized' message to complete handshake
            var initializedPayload = new
            {
                jsonrpc = "2.0",
                method = "notifications/initialized"
            };

            var initializedResp = await client.PostAsJsonAsync(path, initializedPayload, cancellationToken: ct).ConfigureAwait(false);
            initializedResp.EnsureSuccessStatusCode();

            _serverSessions[server.BaseAddress] = sessionId;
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
            // Negotiate session state
            var sessionId = await GetOrCreateSessionAsync(client, server, ct).ConfigureAwait(false);
            EnsureSessionIdHeader(client, sessionId);

            var path = server.BaseAddress.Contains("/mcp", StringComparison.OrdinalIgnoreCase) ? "" : "mcp";
            const string requestId = "1";

            var json = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ctoken =>
            {
                var payload = new { jsonrpc = "2.0", method = "tools/list", id = requestId };
                var resp = await client.PostAsJsonAsync(path, payload, cancellationToken: ctoken).ConfigureAwait(false);
                
                // If session is expired or invalid on host side, safely invalidate local session state
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound || resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    _serverSessions.TryRemove(server.BaseAddress, out _);
                }

                resp.EnsureSuccessStatusCode();
                var rawBody = await resp.Content.ReadAsStringAsync(ctoken).ConfigureAwait(false);
                var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";

                // Parse standard JSON-RPC envelope out of potentially chunked text/event-stream format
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

                tools.Add(new ToolInfo(name, description, inputSchema, "general", server.Name));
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
        // Route to the owning server — no cross-server fallback
        if (_toolToServer.TryGetValue(toolName, out var directAddress))
        {
            var owningServer = _mcpServers.FirstOrDefault(s => s.BaseAddress == directAddress);
            if (owningServer == null)
            {
                _logger.LogError("Tool {ToolName} maps to address {Address} but no matching server config found.", toolName, directAddress);
                return JsonSerializer.Serialize(new { ok = false, error = $"Tool '{toolName}' server config not found." });
            }

            var result = await TryExecuteOnServer(toolName, payloadJson, owningServer, true, cancellationToken).ConfigureAwait(false);
            return result ?? JsonSerializer.Serialize(new { ok = false, error = $"Tool '{toolName}' execution failed on server '{owningServer.Name}'." });
        }

        // Tool not registered in any server — likely a built-in or unknown tool
        _logger.LogWarning("Tool {ToolName} is not registered in any MCP server (routing map size: {MapSize}).", toolName, _toolToServer.Count);
        return JsonSerializer.Serialize(new { ok = false, error = $"Tool '{toolName}' is not registered." });
    }

    async Task<string?> TryExecuteOnServer(string toolName, string payloadJson, McpServerConfig server, bool isOwningServer, CancellationToken ct)
    {
        try
        {
            var client = CreateClientForAddress(server.BaseAddress, server.IsStandardMcp);

            if (server.IsStandardMcp)
            {
                return await ExecuteStandardMcpToolAsync(client, toolName, payloadJson, server, ct).ConfigureAwait(false);
            }
            else
            {
                return await ExecuteCustomToolAsync(client, toolName, payloadJson, server, ct).ConfigureAwait(false);
            }
        }
        catch (BrokenCircuitException<string>)
        {
            if (isOwningServer)
            {
                _logger.LogWarning("Tool execution blocked by circuit breaker for MCP at {BaseAddr}.", server.BaseAddress);
                return JsonSerializer.Serialize(new { ok = false, error = $"Circuit breaker open for server '{server.Name}'." });
            }
            _logger.LogWarning("Tool execution blocked by circuit breaker for MCP at {BaseAddr}; trying next.", server.BaseAddress);
            return null;
        }
        catch (Exception ex)
        {
            if (isOwningServer)
            {
                _logger.LogError(ex, "Failed to execute tool {ToolName} on owning MCP server {BaseAddr}.", toolName, server.BaseAddress);
                return JsonSerializer.Serialize(new { ok = false, error = $"Tool execution failed on server '{server.Name}': {ex.Message}" });
            }
            _logger.LogWarning(ex, "Failed to execute tool {ToolName} on MCP at {BaseAddr}; trying next.", toolName, server.BaseAddress);
            return null;
        }
    }

    async Task<string?> ExecuteCustomToolAsync(HttpClient client, string toolName, string payloadJson, McpServerConfig server, CancellationToken ct)
    {
        var commandPayload = new
        {
            tool_name = toolName,
            payload = payloadJson
        };
        var jsonContent = JsonSerializer.Serialize(commandPayload);
        using var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

        var respText = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ctoken =>
        {
            var resp = await client.PostAsync("mcp/execute_tool", content, ctoken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ctoken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Remote tool execution at {BaseAddr} returned {Status}: {Body}", server.BaseAddress, resp.StatusCode, body);
                throw new InvalidOperationException($"Remote tool execution failed at {server.BaseAddress} with status {resp.StatusCode}");
            }
            return body;
        }, ct).ConfigureAwait(false);

        return respText;
    }

    async Task<string?> ExecuteStandardMcpToolAsync(HttpClient client, string toolName, string payloadJson, McpServerConfig server, CancellationToken ct)
    {
        // Negotiate session state
        var sessionId = await GetOrCreateSessionAsync(client, server, ct).ConfigureAwait(false);
        EnsureSessionIdHeader(client, sessionId);

        // Parse the payload JSON into a JsonElement for the arguments object
        JsonElement argumentsObj;
        try
        {
            argumentsObj = JsonSerializer.Deserialize<JsonElement>(payloadJson);

            // Standard MCP requires arguments to be a JSON object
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
            
            // If session is expired or invalid on host side, safely invalidate local session state
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound || resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                _serverSessions.TryRemove(server.BaseAddress, out _);
            }

            var rawBody = await resp.Content.ReadAsStringAsync(ctoken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Standard MCP tool execution at {BaseAddr} returned {Status}: {Body}", server.BaseAddress, resp.StatusCode, rawBody);
                throw new InvalidOperationException($"Standard MCP tool execution failed at {server.BaseAddress} with status {resp.StatusCode}");
            }

            var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";

            // Parse standard JSON-RPC envelope out of potentially chunked text/event-stream format
            return ExtractJsonRpcResponse(rawBody, contentType, requestId);
        }, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(respText);

        // Check for JSON-RPC protocol-level errors
        if (doc.RootElement.TryGetProperty("error", out var errorElement))
        {
            var errorMessage = errorElement.TryGetProperty("message", out var msgProp)
                ? msgProp.GetString()
                : "Unknown JSON-RPC error";

            _logger.LogWarning("Standard MCP tool execution error from {Name}: {Error}", server.Name, errorMessage);
            return JsonSerializer.Serialize(new { ok = false, error = errorMessage });
        }

        if (!doc.RootElement.TryGetProperty("result", out var result))
        {
            _logger.LogWarning("Standard MCP tool execution response from {Name} had no 'result' property.", server.Name);
            return JsonSerializer.Serialize(new { ok = false, error = "Malformed response from server" });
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
        public bool IsStandardMcp { get; init; } = false;
    }
}