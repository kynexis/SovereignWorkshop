using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Policies;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;

namespace SovereignWorkshop.Server.Hubs;

public class ChatHub : Hub
{
    private static readonly JsonSerializerOptions UnescapedOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly ILogger<ChatHub> _logger;
    private readonly IMcpService _mcpService;
    private readonly ISessionRepository _sessionRepository;
    private readonly ToolExecutionPolicyProvider _policyProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ChatRequestHandler _chatRequestHandler;
    private readonly IArtificerHandler _artificerHandler;
    private readonly MarkdownPlanManager _planManager;
    private readonly IQuestionService _questionService;

    public ChatHub(ILogger<ChatHub> logger, IMcpService mcpService, ISessionRepository sessionRepository,
        ToolExecutionPolicyProvider policyProvider, ChatRequestHandler chatRequestHandler, IServiceScopeFactory scopeFactory,
        IArtificerHandler artificerHandler, MarkdownPlanManager planManager, IQuestionService questionService)
    {
        _logger = logger;
        _mcpService = mcpService;
        _sessionRepository = sessionRepository;
        _policyProvider = policyProvider;
        _chatRequestHandler = chatRequestHandler;
        _scopeFactory = scopeFactory;
        _artificerHandler = artificerHandler;
        _planManager = planManager;
        _questionService = questionService;
    }
    
    public async Task JoinSessionGroup(string sessionId)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, sessionId);
            _logger.LogDebug("Connection {Conn} joined session group {SessionId}", Context.ConnectionId, sessionId);
        }
    }

    /// <summary>
    /// High-performance stream endpoint returning structured stream events directly to the caller.
    /// Manages backpressure natively and terminates execution if the client connection drops.
    /// </summary>
    public async IAsyncEnumerable<ChatStreamItem> StreamChat(
        ClientRequestDto clientDto, 
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var sessionId = clientDto.sessionId;
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, sessionId).ConfigureAwait(false);
        }

        var handler = Context.GetHttpContext()?.RequestServices.GetService<ChatRequestHandler>() 
                      ?? _chatRequestHandler;

        // Use the native SignalR streaming protocol
        var stream = handler.StreamClientRequestAsync(clientDto, cancellationToken);
            
        await foreach (var item in stream.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }
    
    // Legacy support fallback: Drains the IAsyncEnumerable stream to maintain compatibility with older clients.
    public async Task<object> SendChat(ClientRequestDto clientDto)
    {
        var sessionId = clientDto.sessionId;
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, sessionId).ConfigureAwait(false);
        }

        _ = Task.Run(async () => 
        {
            using var scope = _scopeFactory.CreateScope();
            try 
            {
                var handler = scope.ServiceProvider.GetRequiredService<ChatRequestHandler>();
                // Draining the stream will execute the exact same persistence and group broadcast side effects
                await foreach (var _ in handler.StreamClientRequestAsync(clientDto, CancellationToken.None).ConfigureAwait(false))
                {
                    // No action needed; just draining the stream
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background legacy processing failed for session {SessionId}", sessionId);
            }
        });

        return new
        {
            sessionId = sessionId,
            sessionName = "Processing...",
            clientMessageId = clientDto.clientMessageId
        };
    }

    public async Task StreamToken(string conversationId, string token)
    {
        await Clients.Group(conversationId).SendAsync("Token", token).ConfigureAwait(false);
    }
    
    public async Task ExecuteTool(string toolName, string payloadJson, Guid? sessionId = null)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            await Clients.Caller.SendAsync("ToolResult", new { ok = false, error = "toolName required" }).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("Hub: ExecuteTool requested for {ToolName} by connection {Conn}", toolName, Context.ConnectionId);

        string resultJson;
        try
        {
            resultJson = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(ct => _mcpService.ExecuteToolAsync(toolName, payloadJson ?? string.Empty, ct), Context.ConnectionAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MCP tool execution failed for {ToolName}", toolName);
            resultJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, UnescapedOptions);
        }

        var toolMessage = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SemanticRole = "tool",
            Contents = new List<ServerMessageContentPart> { new(resultJson) },
            GhostIdentity = null,
            IsTransient = false,
            DoNotSummarize = false,
            IsForModel = true,
            AttachmentBookmarks = null,
            CreatedUtc = DateTime.UtcNow
        };

        SessionEntityDto? sessionEntity;
        SessionInternalDto sessionDataDto;

        if (sessionId.HasValue)
        {
            sessionEntity = await _sessionRepository.GetByIdAsync(sessionId.Value).ConfigureAwait(false);
            if (sessionEntity == null)
            {
                sessionDataDto = new SessionInternalDto
                {
                    Id = sessionId.Value,
                    Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    CreatedUtc = DateTime.UtcNow,
                    Messages = new List<ServerMessage>()
                };
                sessionEntity = await _sessionRepository.CreateAsync(sessionDataDto).ConfigureAwait(false);
            }
            else
            {
                sessionDataDto = sessionEntity.SessionData;
            }
        }
        else
        {
            sessionDataDto = new SessionInternalDto
            {
                Id = Guid.NewGuid(),
                Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CreatedUtc = DateTime.UtcNow,
                Messages = new List<ServerMessage>()
            };
            sessionEntity = await _sessionRepository.CreateAsync(sessionDataDto).ConfigureAwait(false);
        }

        sessionDataDto.Messages.Add(toolMessage);

        try
        {
            await _sessionRepository.AppendMessageAsync(sessionDataDto.Id, toolMessage).ConfigureAwait(false);
            string sessionIdString = sessionDataDto.Id.ToString();

            await Clients.All.SendAsync("MessageAdded", toolMessage, sessionIdString).ConfigureAwait(false);
            await Clients.Caller.SendAsync("ToolResult", toolMessage, sessionIdString).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed persisting/broadcasting tool message for {ToolName}", toolName);
            await Clients.Caller.SendAsync("ToolResult", new { ok = false, error = "Failed to persist tool result", details = ex.Message }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts blueprint execution from the UI. Fires async and returns immediately.
    /// Progress is streamed via SignalR events (ExecutionStarted, MilestoneStarted, etc.).
    /// </summary>
    public async Task StartExecution(string sessionId, Guid blueprintId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await Clients.Caller.SendAsync("ExecutionError", new { error = "sessionId is required" }).ConfigureAwait(false);
            return;
        }

        // Validate blueprint exists and is grounded
        if (!_planManager.HasActivePlan())
        {
            await Clients.Caller.SendAsync("ExecutionError", new { error = "No active blueprint found. Use /commit-plan first." }).ConfigureAwait(false);
            return;
        }

        var metadata = await _planManager.ReadMetadataAsync().ConfigureAwait(false);

        if (metadata == null || metadata.BlueprintId != blueprintId)
        {
            await Clients.Caller.SendAsync("ExecutionError", new { error = "Blueprint not found or ID mismatch." }).ConfigureAwait(false);
            return;
        }

        if (!metadata.IsGrounded)
        {
            await Clients.Caller.SendAsync("ExecutionError", new { error = "Blueprint is not grounded. Wait for pre-flight grounding to complete." }).ConfigureAwait(false);
            return;
        }

        if (metadata.RequiresHumanIntervention)
        {
            await Clients.Caller.SendAsync("ExecutionError", new { error = "Blueprint requires human intervention. Resolve blockers before executing." }).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("Hub: StartExecution requested for blueprint {BlueprintId} in session {SessionId}", blueprintId, sessionId);

        // Fire async execution in background
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _artificerHandler.ExecuteFullBlueprintAsync(blueprintId, sessionId, Context.ConnectionAborted).ConfigureAwait(false);

                if (result.Success)
                {
                    await Clients.Group(sessionId).SendAsync("ExecutionComplete", new
                    {
                        blueprintId,
                        completedMilestones = result.CompletedMilestones,
                        totalMilestones = result.TotalMilestones
                    }).ConfigureAwait(false);
                }
                else
                {
                    await Clients.Group(sessionId).SendAsync("ExecutionFailed", new
                    {
                        blueprintId,
                        error = result.Error,
                        completedMilestones = result.CompletedMilestones,
                        totalMilestones = result.TotalMilestones
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Blueprint execution failed for {BlueprintId}", blueprintId);
                await Clients.Group(sessionId).SendAsync("ExecutionError", new
                {
                    blueprintId,
                    error = ex.Message
                }).ConfigureAwait(false);
            }
        }, Context.ConnectionAborted);

        await Clients.Caller.SendAsync("ExecutionStarted", new
        {
            blueprintId,
            message = "Execution started in background. Progress events will be streamed."
        }).ConfigureAwait(false);
    }

    public async Task SendObserverAnswer(string sessionId, string answer)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await Clients.Caller.SendAsync("ObserverError", new { error = "sessionId is required" }).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("Observer answer received for session {SessionId}: {Answer}", sessionId, answer);
        await _questionService.CompleteQuestionAsync(sessionId, answer).ConfigureAwait(false);

        // Notify the session group that the question has been answered
        await Clients.Group(sessionId).SendAsync("ObserverAnswered", new
        {
            sessionId
        }).ConfigureAwait(false);
    }

    public async Task DismissObserverQuestion(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await Clients.Caller.SendAsync("ObserverError", new { error = "sessionId is required" }).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("Observer question dismissed for session {SessionId}", sessionId);
        await _questionService.ClearQuestionAsync(sessionId).ConfigureAwait(false);

        await Clients.Group(sessionId).SendAsync("ObserverDismissed", new
        {
            sessionId
        }).ConfigureAwait(false);
    }
}