using Microsoft.AspNetCore.Mvc;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.DTOs;
using SovereignWorkshopServer.Models.Internal;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Services.Adapters;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Utils.BackgroundQueue;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ChatController : ControllerBase
{
    private readonly ILLMClient _chatClient;
    private readonly ILogger<ChatController> _logger;
    private readonly ISessionRepository _sessionRepo;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<ChatHub> _hub;
    private readonly IAttachmentStore _attachmentStore;
    private readonly AttachmentsOptions _attachOpts;
    private readonly IBackgroundTaskQueue _bgQueue;
    private readonly ApplicationDbContext _db;
    private readonly ICodexService _codexService;
    private readonly IContextWeaver _contextWeaver;
    private readonly IDiagnosticsService _diagnosticsService;

    public ChatController(ILLMClient chatClient, ILogger<ChatController> logger,
        ISessionRepository sessionRepo, IHubContext<ChatHub> hub,
        IAttachmentStore attachmentStore, AttachmentsOptions attachOpts, IBackgroundTaskQueue bgQueue,
        IServiceScopeFactory scopeFactory, ApplicationDbContext db, ICodexService codexService, IContextWeaver contextWeaver, IDiagnosticsService diagnosticsService)
    {
        _chatClient = chatClient;
        _logger = logger;
        _sessionRepo = sessionRepo;
        _hub = hub;
        _attachmentStore = attachmentStore;
        _attachOpts = attachOpts;
        _bgQueue = bgQueue;
        _scopeFactory = scopeFactory;
        _db = db;
        _codexService = codexService;
        _contextWeaver = contextWeaver;
        _diagnosticsService = diagnosticsService;
    }

    [HttpPost]
    public async Task<IActionResult> Post([FromBody] CreateMessageRequest? req, CancellationToken ct = default)
    {
        if (req == null) return BadRequest("Request body required.");

        Guid? sessionId = null;
        if (!string.IsNullOrWhiteSpace(req.SessionId) && Guid.TryParse(req.SessionId, out var parsedFromBody))
        {
            sessionId = parsedFromBody;
        }

        var clientMessageId = string.IsNullOrWhiteSpace(req.ClientMessageId) ? null : req.ClientMessageId;

        // Retrieve or create session
        SessionEntityDto? sessionDto = null;
        if (sessionId.HasValue)
        {
            sessionDto = await _sessionRepo.GetByIdAsync(sessionId.Value);
        }

        // If session doesn't exist, or no ID was provided, create a new one.
        if (sessionDto == null)
        {
            var newSessionInternalDto = await CreateNewSessionInternalDtoAsync(req.GhostIdentity, sessionId);
            sessionDto = await _sessionRepo.CreateAsync(newSessionInternalDto);
        }

        var sessionDataDto = sessionDto.SessionData;

        // Process attachments and create the user message DTO
        var (userDto, processedContents) = await ProcessAttachmentsAndCreateUserDto(req, sessionDataDto.Id, clientMessageId, ct);
        sessionDataDto.Messages.Add(userDto);

        // Broadcast and persist the user message
        await BroadcastUserMessage(userDto, ct);
        await PersistUserMessage(sessionDataDto.Id, userDto);

        // RAG: Retrieve context from Codex and process it with ContextWeaver
        var userMessageText = string.Join(" ", req.Contents.Select(c => c.Text));
        List<string>? rawRetrievedContextChunks = null;
        string processedContext = string.Empty;

        // Only perform RAG if a CodexCollectionName is linked to the session
        if (!string.IsNullOrWhiteSpace(sessionDto.CodexCollectionName))
        {
            rawRetrievedContextChunks = await _codexService.GetContextForMessageAsync(sessionDto.CodexCollectionName, userMessageText, req.MinRelevanceScore, ct);

            if (rawRetrievedContextChunks != null && rawRetrievedContextChunks.Any())
            {
                processedContext = await _contextWeaver.ProcessAndInjectContextAsync(rawRetrievedContextChunks, userMessageText, sessionDataDto.Messages, ct);
                var contextPart = new ServerMessageContentPart { Text = processedContext };
                req.Contents.Insert(0, contextPart);
            }
        }

        _diagnosticsService.LogRagOperation(new RagOperationDto
        {
            UserQuery = userMessageText,
            RawChunks = rawRetrievedContextChunks ?? new List<string>(),
            ProcessedContext = processedContext
        });

        // Build the request for the Gemini API
        var llmRequest = new LLMRequest();
        foreach (var message in sessionDataDto.Messages)
        {
            llmRequest.History.Add(new LLMMessage
            {
                Role = message.SemanticRole.Equals("Assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user",
                Content = string.Join(" ", message.Contents.Select(c => c.Text))
            });
        }

        // Get the response from the LLM
        LLMResponse chatResponse;
        ServerMessage assistantDto;
        try
        {
            // If the concrete adapter exposes a helper that returns a ServerMessage directly,
            // prefer to use it (keeps controller code simpler). Fall back to the generic
            // ILLMClient.GetResponseAsync -> CreateAssistantDto path if the adapter isn't available.
            if (_chatClient is GeminiClientAdapter geminiAdapter)
            {
                assistantDto = await geminiAdapter.GetAssistantServerMessageAsync(
                    llmRequest,
                    sessionDataDto.Id,
                    sessionDataDto.CurrentGhostIdentity,
                    clientMessageId,
                    ct).ConfigureAwait(false);
            }
            else
            {
                chatResponse = await _chatClient.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                assistantDto = CreateAssistantDto(sessionDataDto.Id, chatResponse.Content, sessionDataDto.CurrentGhostIdentity);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Chat client call failed.");
            return StatusCode(500, new { error = "Chat client call failed", details = ex.Message });
        }

        // Process and persist the assistant's response
        if (assistantDto != null)
        {
            var assistantText = string.Join(" ", assistantDto.Contents.Select(c => c.Text));
            sessionDataDto.Messages.Add(assistantDto);
            await PersistAndBroadcastAssistantMessage(sessionDataDto.Id, assistantDto, ct);

            // After both user and assistant messages are added, check token count and trigger ContextWeaver if necessary.
            // The ContextWeaver will handle pruning the history.
            const int weaverTokenThreshold = 50_000;
            try
            {
                var currentSessionTokenCount = await _chatClient.CountTokensForMessagesAsync(sessionDataDto.Messages, sessionDataDto.Id.ToString(), ct);
                if (currentSessionTokenCount > weaverTokenThreshold)
                {
                    _logger.LogInformation("Session {SessionId} token count ({TokenCount}) exceeded threshold ({Threshold}). Triggering ContextWeaver.",
                        sessionDataDto.Id, currentSessionTokenCount, weaverTokenThreshold);

                    await _contextWeaver.TriggerWeaveInBackgroundAsync(
                        sessionDataDto.Messages,
                        sessionDataDto.Id.ToString(),
                        (archivedMessages, summary, archivedTokenCount) =>
                        {
                            // This callback is executed after the ContextWeaver has successfully archived and summarized messages.
                            // We need to remove the archived messages from the current session's active history.
                            // Note: This is a simplified approach. In a highly concurrent scenario, you might need to re-fetch the session.
                            foreach (var msg in archivedMessages)
                            {
                                sessionDataDto.Messages.Remove(msg);
                            }
                            _logger.LogInformation("ContextWeaver callback: Removed {Count} messages from active session history for session {SessionId}.",
                                archivedMessages.Count, sessionDataDto.Id);

                            // Optionally, you could broadcast a message to the client here to update the UI if needed.
                            return Task.CompletedTask;
                        },
                        ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking token count or triggering ContextWeaver for session {SessionId}.", sessionDataDto.Id);
            }

            return Ok(new
            {
                reply = assistantText,
                sessionId = sessionDataDto.Id,
                sessionName = sessionDataDto.Name,
                clientMessageId
            });
        }

        // If we reached here, chatResponse had no candidates -> return an error response instead of falling off the end.
        _logger.LogWarning("Chat response contained no candidates for session {SessionId}.", sessionDataDto.Id);
        return StatusCode(502, new { error = "No reply from chat service." });
    }

    private async Task<SessionInternalDto> CreateNewSessionInternalDtoAsync(string? currentGhostIdentity, Guid? id = null)
    {
        return await Task.FromResult(new SessionInternalDto
        {
            Id = id ?? Guid.NewGuid(),
            Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            Messages = new List<ServerMessage>(),
            CurrentGhostIdentity = currentGhostIdentity,
        });
    }

    private async Task<(ServerMessage, List<ServerMessageContentPart>)> ProcessAttachmentsAndCreateUserDto(CreateMessageRequest req, Guid sessionId, string? clientMessageId, CancellationToken ct)
    {
        var processedContents = new List<ServerMessageContentPart>();
        foreach (var contentPart in req.Contents)
        {
            if (!string.IsNullOrWhiteSpace(contentPart.DataUri) && contentPart.DataUri.StartsWith("data:"))
            {
                var attachmentMetadata = await _attachmentStore.SaveAttachmentAsync(contentPart.DataUri, contentPart.Text ?? Guid.NewGuid().ToString(), contentPart.MediaType ?? "application/octet-stream", sessionId);
                var existingAttachment = _db.Attachments.Local.FirstOrDefault(a => a.Id == attachmentMetadata.Id);
                if (existingAttachment == null)
                {
                    _db.Attachments.Add(new AttachmentEntity
                    {
                        Id = attachmentMetadata.Id, FileName = attachmentMetadata.FileName, ContentType = attachmentMetadata.ContentType, RelativePath = attachmentMetadata.RelativePath, Size = attachmentMetadata.Size, UploadedUtc = DateTime.UtcNow, SessionId = sessionId
                    });
                    await _db.SaveChangesAsync(ct);
                }
                processedContents.Add(new ServerMessageContentPart { AttachmentId = attachmentMetadata.Id, MediaType = contentPart.MediaType, Text = contentPart.Text, DataUri = null });
            }
            else
            {
                processedContents.Add(contentPart);
            }
        }

        var userDto = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            SemanticRole = string.IsNullOrWhiteSpace(req.SemanticRole) ? "User" : req.SemanticRole,
            Contents = processedContents,
            GhostIdentity = req.GhostIdentity,
            IsTransient = req.IsTransient,
            DoNotSummarize = false,
            IsForModel = req.IsForModel,
            AttachmentBookmarks = req.AttachmentBookmarks != null ? new List<string>(req.AttachmentBookmarks) : null,
            CreatedUtc = req.CreatedUtc ?? DateTime.UtcNow,
            ClientMessageId = clientMessageId
        };
        return (userDto, processedContents);
    }

    private async Task BroadcastUserMessage(ServerMessage user, CancellationToken ct)
    {
        try
        {
            await _hub.Clients.All.SendAsync("MessageAdded", user, user.SessionId.ToString(), user.ClientMessageId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Broadcasting user message via SignalR failed.");
        }
    }

    private async Task PersistUserMessage(Guid sessionId, ServerMessage user)
    {
        try
        {
            await _bgQueue.EnqueueAsync(async _ =>
            {
                using var scope = _scopeFactory.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
                await repo.AppendMessageAsync(sessionId, user);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue background persistence for user message.");
        }
    }

    private ServerMessage CreateAssistantDto(Guid sessionId, string assistantText, string? ghostIdentity)
    {
        return new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            SemanticRole = "Assistant",
            Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart(assistantText) },
            GhostIdentity = ghostIdentity,
            CreatedUtc = DateTime.UtcNow
        };
    }

    private async Task PersistAndBroadcastAssistantMessage(Guid sessionId, ServerMessage assistant, CancellationToken ct)
    {
        try
        {
            await _bgQueue.EnqueueAsync(async _ =>
            {
                using var scope = _scopeFactory.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
                await repo.AppendMessageAsync(sessionId, assistant);
            });

            await _hub.Clients.All.SendAsync("MessageAdded", assistant, sessionId.ToString(), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue or broadcast assistant message.");
        }
    }
}
