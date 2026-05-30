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
    private readonly List<string> _mcpBaseAddresses;

    // Use IHttpClientFactory so we can call the external MCP server
     public McpService(ILogger<McpService> logger, IHttpClientFactory httpFactory, ToolExecutionPolicyProvider policyProvider, IConfiguration cfg)
    {
        _logger = logger;
        _httpFactory = httpFactory;
        _policyProvider = policyProvider;

        // Read configured MCP servers (array), fallback to single McpServer:BaseAddress for compatibility
        _mcpBaseAddresses = new List<string>();
        var servers = cfg.GetSection("McpServers").Get<List<McpServerConfig>>() ?? new List<McpServerConfig>();
        if (servers.Any())
        {
            foreach (var s in servers)
            {
                if (!string.IsNullOrWhiteSpace(s.BaseAddress))
                    _mcpBaseAddresses.Add(s.BaseAddress.TrimEnd('/') + "/");
            }
        }
        else
        {
            var single = cfg["McpServer:BaseAddress"];
            if (!string.IsNullOrWhiteSpace(single))
                _mcpBaseAddresses.Add(single.TrimEnd('/') + "/");
        }
        if (!_mcpBaseAddresses.Any())
        {
            // Default to localhost:5150 if nothing configured
            _mcpBaseAddresses.Add("http://localhost:5150/");
        }
    }

    private HttpClient CreateClientForAddress(string baseAddr)
    {
        // Create an HttpClient using the factory but ensure BaseAddress is set per target.
        var client = _httpFactory.CreateClient(); // unnamed client
        client.BaseAddress = new Uri(baseAddr);
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }

    public async Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default)
    {
        var merged = new Dictionary<string, ToolInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var baseAddr in _mcpBaseAddresses)
        {
            try
            {
                var client = CreateClientForAddress(baseAddr);

                // Use the same policy for outbound calls to protect against remote failures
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
                    // merge by name, prefer earlier configured server (keeps deterministic priorities)
                    if (!merged.ContainsKey(t.Name))
                        merged[t.Name] = t;
                }
            }
            catch (BrokenCircuitException<string>)
            {
                _logger.LogWarning("Tool listing blocked by circuit breaker for MCP at {BaseAddr}; trying next.", baseAddr);
                continue;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch tools from MCP at {BaseAddr}; trying next.", baseAddr);
                continue;
            }
        }

        if (merged.Count == 0)
        {
            _logger.LogWarning("All configured MCP servers failed to list tools; returning fallback list.");
            // Optional fallback to local static list if remote calls fail
            // return new List<ToolInfo>
            // {
            //     new ToolInfo("echo", "Echo a payload back", new InputSchema("object", new Dictionary<string, PropertyDetails>
            //     {
            //         ["message"] = new PropertyDetails("string", "ServerMessage to echo")
            //     }, new List<string>{ "message" }))
            // };
        }

        return merged.Values.ToList();
    }

    public async Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default)
    {
        foreach (var baseAddr in _mcpBaseAddresses)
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

                // Execute the outbound POST under the tool-policy (defense-in-depth)
                var respText = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ct =>
                {
                    var resp = await client.PostAsync("mcp/execute_tool", content, ct).ConfigureAwait(false);
                    var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        _logger.LogWarning("Remote tool execution at {BaseAddr} returned {Status}: {Body}", baseAddr, resp.StatusCode, body);
                        // try the next server instead of returning immediately
                        throw new InvalidOperationException($"Remote tool execution failed at {baseAddr} with status {resp.StatusCode}");
                    }
                    return body;
                }, cancellationToken).ConfigureAwait(false);

                return respText;
            }
            catch (BrokenCircuitException<string>)
            {
                _logger.LogWarning("Tool execution blocked by circuit breaker for MCP at {BaseAddr}; trying next.", baseAddr);
                continue;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to execute tool {ToolName} on MCP at {BaseAddr}; trying next.", toolName, baseAddr);
                continue;
            }
        }

        _logger.LogError("Tool {ToolName} could not be executed on any configured MCP server.", toolName);
        return JsonSerializer.Serialize(new { ok = false, error = "No MCP servers available" });
    }

    // small POCO for configuration mapping
    private record McpServerConfig
    {
        public string Name { get; init; } = string.Empty;
        public string BaseAddress { get; init; } = string.Empty;
    }
}