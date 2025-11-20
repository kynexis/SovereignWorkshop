using System.Text;
using Polly.CircuitBreaker;
using Newtonsoft.Json;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.MCP;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Policies;

namespace SovereignWorkshopServer.Services;

public class McpService : IMcpService
{
    private readonly ILogger<McpService> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ToolExecutionPolicyProvider _policyProvider;

    // Use IHttpClientFactory so we can call the external MCP server
    public McpService(ILogger<McpService> logger, IHttpClientFactory httpFactory, ToolExecutionPolicyProvider policyProvider)
    {
        _logger = logger;
        _httpFactory = httpFactory;
        _policyProvider = policyProvider;
    }

    public async Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var client = _httpFactory.CreateClient("McpServer");

            // Use the same policy for outbound calls to protect against remote failures
            var json = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ct =>
            {
                var resp = await client.GetAsync("mcp/list_tools", ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            var tools = JsonConvert.DeserializeObject<List<ToolInfo>>(json);
            return tools ?? new List<ToolInfo>();
        }
        catch (BrokenCircuitException<string>)
        {
            _logger.LogWarning("Tool listing blocked by circuit breaker; returning empty list.");
            return new List<ToolInfo>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch tools from remote MCP server; falling back to local example list.");
            // Optional fallback to local static list if remote call fails
            return new List<ToolInfo>
            {
                new ToolInfo("echo", "Echo a payload back", new InputSchema("object", new Dictionary<string, PropertyDetails>
                {
                    ["message"] = new PropertyDetails("string", "ServerMessage to echo")
                }, new List<string>{ "message" }))
            };
        }
    }

    public async Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default)
    {
        try
        {
            var client = _httpFactory.CreateClient("McpServer");

            var commandPayload = new
            {
                ToolName = toolName,
                Payload = payloadJson
            };
            var jsonContent = JsonConvert.SerializeObject(commandPayload);
            using var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            // Execute the outbound POST under the tool-policy (defense-in-depth)
            var respText = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(async ct =>
            {
                var resp = await client.PostAsync("mcp/execute_tool", content, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Remote tool execution returned {Status}: {Body}", resp.StatusCode, body);
                    // return wrapped error so callers get consistent JSON
                    return JsonConvert.SerializeObject(new { ok = false, status = (int)resp.StatusCode, body });
                }
                return body;
            }, cancellationToken).ConfigureAwait(false);

            return respText;
        }
        catch (BrokenCircuitException<string>)
        {
            _logger.LogWarning("Tool execution blocked by circuit breaker for tool {ToolName}", toolName);
            return JsonConvert.SerializeObject(new { ok = false, error = "Tool execution temporarily unavailable (circuit open)." });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute tool {ToolName} on remote MCP server.", toolName);
            return JsonConvert.SerializeObject(new { ok = false, error = ex.Message });
        }
    }
}