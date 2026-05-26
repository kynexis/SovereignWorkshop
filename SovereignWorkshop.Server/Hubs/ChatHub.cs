using Newtonsoft.Json;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Policies;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Hubs;

public class ChatHub : Hub
{
    private readonly ILogger<ChatHub> _logger;
    private readonly IMcpService _mcpService;
    private readonly ISessionRepository _sessionRepository;
    private readonly ToolExecutionPolicyProvider _policyProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ChatRequestHandler _chatRequestHandler;

    public ChatHub(ILogger<ChatHub> logger, IMcpService mcpService, ISessionRepository sessionRepository,
        ToolExecutionPolicyProvider policyProvider, ChatRequestHandler chatRequestHandler, IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _mcpService = mcpService;
        _sessionRepository = sessionRepository;
        _policyProvider = policyProvider;
        _chatRequestHandler = chatRequestHandler;
        _scopeFactory = scopeFactory;
    }
    
    public async Task JoinSessionGroup(string sessionId)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, sessionId);
            _logger.LogDebug("Connection {Conn} joined session group {SessionId}", Context.ConnectionId, sessionId);
        }
    }
    
    // allow clients to send a full chat request via SignalR. Returns a lightweight ack.
    public async Task<object> SendChat(ClientRequestDto clientDto)
    {
        var sessionId = clientDto.sessionId;
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, sessionId);
        }

        // Capture the scope factory to create a new scope in the background
        _ = Task.Run(async () => 
        {
            using var scope = _scopeFactory.CreateScope();
            try 
            {
                // Resolve a FRESH handler from the new scope
                var handler = scope.ServiceProvider.GetRequiredService<ChatRequestHandler>();
                await handler.ProcessClientRequestAsync(clientDto, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background chat processing failed for session {SessionId}", sessionId);
            }
        });

        return new
        {
            sessionId = sessionId,
            sessionName = "Processing...",
            clientMessageId = clientDto.clientMessageId
        };
    }

    // Example: send partial streaming updates (if you implement token streaming)
    public async Task StreamToken(string conversationId, string token)
    {
        await Clients.Group(conversationId).SendAsync("Token", token);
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
        var toolMessage = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SemanticRole = "tool",
            Contents = new List<ServerMessageContentPart> { new(resultJson) },
            GhostIdentity = null,
            IsTransient = false,
            DoNotSummarize = false,
            IsForModel = false,
            AttachmentBookmarks = null,
            CreatedUtc = DateTime.UtcNow
        };

        // Retrieve or create session
        SessionEntityDto? sessionEntity;
        SessionInternalDto sessionDataDto; // Fully qualify the type

        if (sessionId.HasValue)
        {
            sessionEntity = await _sessionRepository.GetByIdAsync(sessionId.Value);
            if (sessionEntity == null)
            {
                // If session not found, create a new one
                sessionDataDto = new SessionInternalDto // Fully qualify
                {
                    Id = sessionId.Value,
                    Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    CreatedUtc = DateTime.UtcNow,
                    Messages = new List<ServerMessage>() // Direct assignment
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
            sessionDataDto = new SessionInternalDto // Fully qualify
            {
                Id = Guid.NewGuid(),
                Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CreatedUtc = DateTime.UtcNow,
                Messages = new List<ServerMessage>() // Direct assignment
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
