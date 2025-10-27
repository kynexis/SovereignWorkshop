using Newtonsoft.Json;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Services;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Policies;

namespace SovereignWorkshopServer.Hubs;

public class ChatHub : Hub
{
    private readonly ILogger<ChatHub> _logger;
    private readonly IMcpService _mcpService;
    private readonly ISessionRepository _sessionRepository; // Changed from IMessageRepository
    private readonly ToolExecutionPolicyProvider _policyProvider;

    public ChatHub(ILogger<ChatHub> logger, IMcpService mcpService, ISessionRepository sessionRepository, ToolExecutionPolicyProvider policyProvider) // Changed constructor
    {
        _logger = logger;
        _mcpService = mcpService;
        _sessionRepository = sessionRepository; // Assigned to new repo
        _policyProvider = policyProvider;
    }

    // Example: client calls "SendMessage" -> server broadcasts "MessageReceived"
    public async Task SendMessage(string user, string message)
    {
        // You can add server-side handling, persistence, model calls, etc. here
        await Clients.All.SendAsync("MessageReceived", user, message);
    }

    // Example: send partial streaming updates (if you implement token streaming)
    public async Task StreamToken(string conversationId, string token)
    {
        await Clients.Group(conversationId).SendAsync("Token", token);
    }

    // You can override OnConnectedAsync/OnDisconnectedAsync as needed to manage groups/sessions
    public override Task OnConnectedAsync()
    {
        // Optionally associate connection with user/session
        return base.OnConnectedAsync();
    }
    
    // Placeholder / minimal MCP integration:
    // The frontend can call this hub method to request a tool execution.
    // The hub invokes IMcpService.ExecuteToolAsync(toolName, payloadJson) and then:
    //  - persists the result as a tool/system message (via ISessionRepository)
    //  - broadcasts the persisted message to all connected clients (MessageAdded)
    public async Task ExecuteTool(string toolName, string payloadJson, Guid? sessionId = null) // Added sessionId
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            await Clients.Caller.SendAsync("ToolResult", new { ok = false, error = "toolName required" });
            return;
        }

        _logger.LogInformation("Hub: ExecuteTool requested for {ToolName} by connection {Conn}", toolName, Context.ConnectionId);

        string resultJson;
        try
        {
            // Execute with the shared policy
            resultJson = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(ct => _mcpService.ExecuteToolAsync(toolName, payloadJson ?? string.Empty, ct), Context.ConnectionAborted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MCP tool execution failed for {ToolName}", toolName);
            resultJson = JsonConvert.SerializeObject(new { ok = false, error = ex.Message });
        }

        // Build a tool message DTO to persist and broadcast.
        var toolMessage = new GhostChatMessageDto
        {
            Id = Guid.NewGuid(),
            SemanticRole = "tool",
            Contents = new List<ChatMessageContentPartDto> { new ChatMessageContentPartDto(resultJson) },
            GhostIdentity = null,
            IsTransient = false,
            DoNotSummarize = false,
            IsForModel = false,
            AttachmentBookmarks = null,
            CreatedUtc = DateTime.UtcNow
        };

        // Retrieve or create session
        SessionEntityDto? sessionEntity;
        SovereignWorkshopServer.Repositories.SessionInternalDto sessionDataDto; // Fully qualify the type

        if (sessionId.HasValue)
        {
            sessionEntity = await _sessionRepository.GetByIdAsync(sessionId.Value);
            if (sessionEntity == null)
            {
                // If session not found, create a new one
                sessionDataDto = new SovereignWorkshopServer.Repositories.SessionInternalDto // Fully qualify
                {
                    Id = sessionId.Value,
                    Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    CreatedUtc = DateTime.UtcNow,
                    Messages = new List<GhostChatMessageDto>() // Direct assignment
                };
                sessionEntity = await _sessionRepository.CreateAsync(sessionDataDto);
            }
            else
            {
                sessionDataDto = sessionEntity.SessionData;
            }
        }
        else
        {
            // Create a new session if no sessionId is provided
            sessionDataDto = new SovereignWorkshopServer.Repositories.SessionInternalDto // Fully qualify
            {
                Id = Guid.NewGuid(),
                Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CreatedUtc = DateTime.UtcNow,
                Messages = new List<GhostChatMessageDto>() // Direct assignment
            };
            sessionEntity = await _sessionRepository.CreateAsync(sessionDataDto);
        }

        // Add tool message to session
        sessionDataDto.Messages.Add(toolMessage);

        try
        {
            // Persist the tool result so it becomes part of session history.
            // Use AppendMessageAsync instead of UpdateAsync
            await _sessionRepository.AppendMessageAsync(sessionDataDto.Id, toolMessage);

            string sessionIdString = sessionDataDto.Id.ToString();

            // Broadcast to all clients (or choose a group/connection as needed)
            await Clients.All.SendAsync("MessageAdded", toolMessage, sessionIdString);
            // Also send a direct ToolResult event to the caller for immediate UI feedback
            await Clients.Caller.SendAsync("ToolResult", toolMessage, sessionIdString);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed persisting/broadcasting tool message for {ToolName}", toolName);
            // Still return the raw result to the caller so the UI sees the outcome.
            await Clients.Caller.SendAsync("ToolResult", new { ok = false, error = "Failed to persist tool result", details = ex.Message });
        }
    }
}
