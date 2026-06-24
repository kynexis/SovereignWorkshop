using System.Text;
using System.Text.Json;
using Polly.CircuitBreaker;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.MCP;
using SovereignWorkshop.Server.Policies;

namespace SovereignWorkshop.Server.Services;

public class McpService : IMcpService
{
    private readonly ILogger<McpService> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ToolExecutionPolicyProvider _policyProvider;
    private readonly List<McpServerConfig> _mcpServers;
    private readonly Dictionary<string, string> _toolToServer = new(StringComparer.OrdinalIgnoreCase);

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

    private HttpClient CreateClientForAddress(string baseAddr)
    {
        var client = _httpFactory.CreateClient();
        client.BaseAddress = new Uri(baseAddr);
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }

    public async Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default)
    {
        var merged = new Dictionary<string, ToolInfo>(StringComparer.OrdinalIgnoreCase);
        _toolToServer.Clear();

        foreach (var server in _mcpServers)
        {
            try
            {
                var client = CreateClientForAddress(server.BaseAddress);

                var json = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ct =>
                {
                    var resp = await client.GetAsync("mcp/list_tools", ct).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);

                var tools = JsonSerializer.Deserialize<List<ToolInfo>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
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
                        _toolToServer[enriched.Name] = server.BaseAddress;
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

        return merged.Values.ToList();
    }

    public async Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default)
    {
        // Try direct routing first
        if (_toolToServer.TryGetValue(toolName, out var directAddress))
        {
            var result = await TryExecuteOnServer(toolName, payloadJson, directAddress, cancellationToken).ConfigureAwait(false);
            if (result != null) return result;
        }

        // Fallback: try all servers
        foreach (var server in _mcpServers)
        {
            if (_toolToServer.ContainsKey(toolName) && server.BaseAddress == _toolToServer[toolName])
                continue; // Already tried via direct routing

            var result = await TryExecuteOnServer(toolName, payloadJson, server.BaseAddress, cancellationToken).ConfigureAwait(false);
            if (result != null) return result;
        }

        _logger.LogError("Tool {ToolName} could not be executed on any configured MCP server.", toolName);
        return JsonSerializer.Serialize(new { ok = false, error = "No MCP servers available" });
    }

    async Task<string?> TryExecuteOnServer(string toolName, string payloadJson, string baseAddr, CancellationToken ct)
    {
        try
        {
            var client = CreateClientForAddress(baseAddr);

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
                    _logger.LogWarning("Remote tool execution at {BaseAddr} returned {Status}: {Body}", baseAddr, resp.StatusCode, body);
                    throw new InvalidOperationException($"Remote tool execution failed at {baseAddr} with status {resp.StatusCode}");
                }
                return body;
            }, ct).ConfigureAwait(false);

            return respText;
        }
        catch (BrokenCircuitException<string>)
        {
            _logger.LogWarning("Tool execution blocked by circuit breaker for MCP at {BaseAddr}; trying next.", baseAddr);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to execute tool {ToolName} on MCP at {BaseAddr}; trying next.", toolName, baseAddr);
            return null;
        }
    }

    private record McpServerConfig
    {
        public string Name { get; init; } = string.Empty;
        public string BaseAddress { get; init; } = string.Empty;
        public string[]? DefaultCategories { get; init; } = null;
    }
}
