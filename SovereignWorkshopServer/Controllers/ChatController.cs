using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.DTOs;
using SovereignWorkshopServer.Models.Internal;
using SovereignWorkshopServer.Models.Mappers;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Services.Adapters;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Utils;
using SovereignWorkshopServer.Utils.BackgroundQueue;
using SovereignWorkshopServer.Utils.Converters;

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
    private readonly IAttachmentProcessor _attachmentProcessor;
    private readonly AttachmentsOptions _attachOpts;
    private readonly IBackgroundTaskQueue _bgQueue;
    private readonly ApplicationDbContext _db;
    private readonly ICodexService? _codexService;
    private readonly IContextWeaver _contextWeaver;
    private readonly IContextSynthesizer _contextSynthesizer;
    private readonly IDiagnosticsService _diagnosticsService;

    public ChatController(ILLMClient chatClient, ILogger<ChatController> logger,
        ISessionRepository sessionRepo, IHubContext<ChatHub> hub,
        IAttachmentStore attachmentStore, AttachmentsOptions attachOpts, IBackgroundTaskQueue bgQueue,
        IServiceScopeFactory scopeFactory, ApplicationDbContext db, IServiceProvider serviceProvider,
        IContextWeaver contextWeaver, IContextSynthesizer contextSynthesizer, IDiagnosticsService diagnosticsService, IAttachmentProcessor attachmentProcessor)
    {
        _chatClient = chatClient;
        _logger = logger;
        _sessionRepo = sessionRepo;
        _hub = hub;
        _attachmentStore = attachmentStore;
        _attachmentProcessor = attachmentProcessor;
        _attachOpts = attachOpts;
        _bgQueue = bgQueue;
        _scopeFactory = scopeFactory;
        _db = db;
        // Resolve ICodexService optionally so ChatController can be constructed when Codex is disabled.
        _codexService = serviceProvider.GetService(typeof(ICodexService)) as ICodexService;
        _contextWeaver = contextWeaver;
        _contextSynthesizer = contextSynthesizer;
        _diagnosticsService = diagnosticsService;
    }

    // TODO: Refactor to pure SignalR instead of Hybrid communication (REST + SignalR)
    [HttpPost]
    public async Task<IActionResult> Post(CancellationToken ct = default)
    {
        // Deserialize the client DTO directly
        ClientRequestDto? clientDto;
        try
        {
            clientDto = await System.Text.Json.JsonSerializer.DeserializeAsync<ClientRequestDto>(Request.Body,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize incoming ClientRequestDto.");
            return BadRequest("Invalid request payload.");
        }

        if (clientDto == null) return BadRequest("Request body required.");


        Guid? sessionId = null;
        if (!string.IsNullOrWhiteSpace(clientDto.sessionId) &&
            Guid.TryParse(clientDto.sessionId, out var parsedFromBody))
        {
            sessionId = parsedFromBody;
        }

        var clientMessageId = string.IsNullOrWhiteSpace(clientDto.clientMessageId) ? null : clientDto.clientMessageId;

        // Retrieve or create session
        SessionEntityDto? sessionDto = null;
        // Treat Guid.Empty (0000...) as "no session provided".
        if (sessionId.HasValue && sessionId.Value != Guid.Empty)
        {
            sessionDto = await _sessionRepo.GetByIdAsync(sessionId.Value);
        }

        if (sessionDto == null)
        {
            // No existing session found — create a new session and persist it.
            // Use the client's ghost identity (if any) for the new session.
            var newInternal = await CreateNewSessionInternalDtoAsync(clientDto.ghostIdentity,
                id: sessionId.HasValue && sessionId.Value != Guid.Empty ? sessionId.Value : null);
            sessionDto = await _sessionRepo.CreateAsync(newInternal);
            _logger.LogInformation("Created new session {SessionId} for incoming chat request.", sessionDto.Id);
        }

        // Ensure sessionDataDto is available (either existing or just created)
        var sessionDataDto = sessionDto.SessionData;

        // 1) Process attachments into content parts
        var processedContents = await ProcessAttachmentsAsync(clientDto, sessionDataDto.Id, ct);

        // 2) Create user DTO from client DTO  processed contents
        var userDto = CreateUserDto(clientDto, sessionDataDto.Id, clientMessageId, processedContents);
        sessionDataDto.Messages.Add(userDto);

        // 3) Broadcast and persist the user message (persistence is conditional by semantic role)
        await BroadcastUserMessage(userDto, ct);
        await EnqueuePersistMessageAsync(sessionDataDto.Id, userDto);

        // Determine effective system instruction:
        // - Prefer the persisted session-level instruction if present.
        // - Otherwise fall back to incoming client instruction.
        // If the client supplied a different instruction, update the session-level instruction (single source of truth).
        string? sessionLevelSystem = sessionDataDto.SystemInstructions?.Trim();
        string? incomingSystem = string.IsNullOrWhiteSpace(clientDto.systemInstructions)
            ? null
            : clientDto.systemInstructions.Trim();

        // Decide the effective system instruction to pass to the LLM:
        var effectiveSystemInstruction = sessionLevelSystem ?? incomingSystem;

        // If the client provided a system instruction and it differs from the stored session-level one,
        // update the session-level value (do not persist as a message).
        if (!string.IsNullOrWhiteSpace(incomingSystem) &&
            !string.Equals(incomingSystem, sessionLevelSystem, StringComparison.Ordinal))
        {
            try
            {
                var updateSucceeded =
                    await _sessionRepo.UpdateSystemInstructionsAsync(sessionDataDto.Id, incomingSystem);
                if (updateSucceeded)
                {
                    sessionDataDto.SystemInstructions = incomingSystem; // keep in-memory DTO up-to-date
                    _logger.LogInformation("Updated session-level SystemInstructions for session {SessionId}.",
                        sessionDataDto.Id);
                    effectiveSystemInstruction = incomingSystem;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to update session-level system instructions for session {SessionId}. Continuing without failing request.",
                    sessionDataDto.Id);
            }
        }

        // RAG: Retrieve context from Codex and process it with ContextWeaver
        var userMessageText = string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());
        List<string>? rawRetrievedContextChunks = null;
        string processedContext = string.Empty;

        if (!string.IsNullOrWhiteSpace(sessionDto.CodexCollectionName))
        {
            rawRetrievedContextChunks = await _codexService.GetContextForMessageAsync(sessionDto.CodexCollectionName,
                userMessageText, clientDto.modelSettings?.minRelevanceScore ?? 0.0, ct);

            if (rawRetrievedContextChunks != null && rawRetrievedContextChunks.Any())
            {
                // Map client model settings (DTO) to internal ModelSettings via a dedicated mapper
                var mappedModelSettings = ModelSettingsMapper.Map(clientDto.modelSettings);

                // Get synthesized context (already filtered inside ContextSynthesizer). Do NOT insert it into clientDto.contents.
                // Pass the injected context explicitly into the LLMRequestBuilder so it is composed once and deterministically.
                processedContext = await _contextSynthesizer.ProcessAndInjectContextAsync(rawRetrievedContextChunks,
                    userMessageText,
                    sessionDataDto.Messages, mappedModelSettings, ct);
            }
        }

        _diagnosticsService.LogRagOperation(new RagOperationDto
        {
            UserQuery = userMessageText,
            RawChunks = rawRetrievedContextChunks ?? new List<string>(),
            ProcessedContext = processedContext
        });

        // Build the LLM request from the client DTO
        // Create a small "override" ClientRequestDto that has systemInstructions set to the effective value,
        // so BuildFromClientDto will prepend the correct system instruction into the LLM history.
        var clientDtoEffective = clientDto with { systemInstructions = effectiveSystemInstruction };
        var llmRequest =
            LLMRequestBuilder.BuildFromClientDto(clientDtoEffective, sessionDataDto.Messages, processedContext,
                overrides: null);

        _logger.LogDebug("LLM Request History (count={Count}): {@LlmRequestHistory}", llmRequest.History.Count,
            llmRequest.History);

        // Persist synthesized system context exactly once if it was included in the LLM request history
        // and hasn't already been persisted in sessionDataDto.Messages.
        try
        {
            if (!string.IsNullOrWhiteSpace(processedContext))
            {
                // Detect whether builder actually injected the "[Retrieved Context]" system entry
                var markerContent = $"[Retrieved Context]\n{processedContext.Trim()}";
                var injectedInHistory = llmRequest.History.Any(h =>
                    string.Equals(h.Role ?? string.Empty, "system", StringComparison.OrdinalIgnoreCase)
                    && string.Equals((h.Content ?? string.Empty).Trim(), markerContent,
                        StringComparison.OrdinalIgnoreCase));

                if (injectedInHistory)
                {
                    var alreadyPersisted = sessionDataDto.Messages.Any(m =>
                        string.Equals(m.SemanticRole ?? string.Empty, "System", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(
                            string.Join(" ",
                                m.Contents?.Select(c => c.Text).Where(t => !string.IsNullOrEmpty(t)) ??
                                Enumerable.Empty<string>()).Trim(),
                            processedContext.Trim(), StringComparison.OrdinalIgnoreCase));

                    if (!alreadyPersisted)
                    {
                        var systemMsg = new ServerMessage
                        {
                            Id = Guid.NewGuid(),
                            SessionId = sessionDataDto.Id,
                            SemanticRole = "System",
                            Contents = new List<ServerMessageContentPart>
                                { new ServerMessageContentPart(processedContext) },
                            GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                            IsTransient = true, // do not show in UI
                            DoNotSummarize = true,
                            IsForModel = true,
                            ClientMessageId = null,
                            CreatedUtc = DateTime.UtcNow
                        };

                        // Add to in-memory session DTO and enqueue persistence (no broadcast).
                        sessionDataDto.Messages.Add(systemMsg);
                        await EnqueuePersistMessageAsync(sessionDataDto.Id, systemMsg);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist synthesized system context for session {SessionId}",
                sessionDataDto.Id);
            // don't fail the overall chat request for persistence failures; continue.
        }

        // Get the response from the LLM
        LLMResponse chatResponse;
        ServerMessage assistantDto;
        try
        {
            if (_chatClient is GeminiClientAdapter geminiAdapter)
            {
                assistantDto = await geminiAdapter.GetAssistantServerMessageAsync(
                    llmRequest,
                    sessionDataDto.Id,
                    sessionDataDto.CurrentGhostIdentity,
                    clientMessageId,
                    ct).ConfigureAwait(false);
            }
            else if (_chatClient is VertexAIClientAdapter vertexAdapter)
            {
                assistantDto = await vertexAdapter.GetAssistantServerMessageAsync(
                    llmRequest,
                    sessionDataDto.Id,
                    sessionDataDto.CurrentGhostIdentity,
                    clientMessageId,
                    ct).ConfigureAwait(false);
            }
            else
            {
                chatResponse = await _chatClient.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                assistantDto = CreateAssistantDto(sessionDataDto.Id, chatResponse.Content,
                    sessionDataDto.CurrentGhostIdentity);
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
            // Persist (if allowed by semantic role) and broadcast assistant message
            await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto);
            try
            {
                await _hub.Clients.All.SendAsync("MessageAdded", assistantDto, sessionDataDto.Id.ToString(),
                    assistantDto.ClientMessageId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Broadcasting assistant message via SignalR failed.");
            }

            // After both user and assistant messages are added, check token count and trigger ContextWeaver if necessary.
            // The ContextWeaver will handle pruning the history.
            const int weaverTokenThreshold = 50_000;
            try
            {
                var currentSessionTokenCount =
                    await _chatClient.CountTokensForMessagesAsync(sessionDataDto.Messages,
                        sessionDataDto.Id.ToString(), ct);
                if (currentSessionTokenCount > weaverTokenThreshold)
                {
                    _logger.LogInformation(
                        "Session {SessionId} token count ({TokenCount}) exceeded threshold ({Threshold}). Triggering ContextWeaver.",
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

                            _logger.LogInformation(
                                "ContextWeaver callback: Removed {Count} messages from active session history for session {SessionId}.",
                                archivedMessages.Count, sessionDataDto.Id);

                            // Optionally, you could broadcast a message to the client here to update the UI if needed.
                            return Task.CompletedTask;
                        },
                        ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error checking token count or triggering ContextWeaver for session {SessionId}.",
                    sessionDataDto.Id);
            }

            return Ok(new
            {
                reply = assistantText,
                sessionId = sessionDataDto.Id,
                sessionName = sessionDataDto.Name,
                clientMessageId
            });
        }

        _logger.LogWarning("Chat response contained no candidates for session {SessionId}.", sessionDataDto.Id);
        return StatusCode(502, new { error = "No reply from chat service." });
    }

    private async Task<SessionInternalDto> CreateNewSessionInternalDtoAsync(string? currentGhostIdentity,
        Guid? id = null)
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

    private async Task<List<ServerMessageContentPart>> ProcessAttachmentsAsync(
        ClientRequestDto clientDto, Guid sessionId, CancellationToken ct)
    {
        // Convert client-provided content parts into the same shape AttachmentProcessor expects.
        var processedContents = await _attachmentProcessor.ProcessAsync(clientDto, sessionId, ct).ConfigureAwait(false);
        return processedContents;
    }

    private ServerMessage CreateUserDto(ClientRequestDto clientDto, Guid sessionId, string? clientMessageId,
        List<ServerMessageContentPart> processedContents)
    {
        var userDto = new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            SemanticRole = string.IsNullOrWhiteSpace(clientDto.semanticRole) ? "User" : clientDto.semanticRole,
            Contents = processedContents,
            GhostIdentity = clientDto.ghostIdentity,
            IsTransient = clientDto.isTransient,
            DoNotSummarize = clientDto.doNotSummarize,
            IsForModel = clientDto.isForModel,
            AttachmentBookmarks = clientDto.attachmentBookmarks != null
                ? new List<string>(clientDto.attachmentBookmarks)
                : null,
            ClientMessageId = string.IsNullOrWhiteSpace(clientMessageId)
                ? clientDto.clientMessageId
                : clientMessageId,
            // Ensure CreatedUtc is an explicit UTC DateTime
            CreatedUtc = ParseClientCreatedUtcToUtc.Parse(clientDto.createdUtc)
        };

        return userDto;
    }
    
    private ServerMessage CreateAssistantDto(Guid sessionId, string assistantText, string? ghostIdentity)
    {
        return new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            SemanticRole = "Assistant",
            Contents = new List<ServerMessageContentPart> { new(assistantText) },
            GhostIdentity = ghostIdentity,
            // Use explicit UTC kind for assistant timestamp
            CreatedUtc = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc),
            ClientMessageId = null
        };
    }

    private async Task BroadcastUserMessage(ServerMessage user, CancellationToken ct)
    {
        try
        {
            await _hub.Clients.All.SendAsync("MessageAdded", user, user.SessionId.ToString(), user.ClientMessageId,
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Broadcasting user message via SignalR failed.");
        }
    }

    /// <summary>
    /// Enqueue message persistence if the message semantic role is allowed to be persisted.
    /// By policy, skip persisting messages of roles: notification, error, diagnostics.
    /// Persist user, assistant, tool, system, developer, etc.
    /// </summary>
    private async Task EnqueuePersistMessageAsync(Guid sessionId, ServerMessage message)
    {
        try
        {
            if (message == null) return;

            var role = (message.SemanticRole ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(role))
            {
                role = "User";
            }

            // Roles we DO NOT persist
            var doNotPersist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "notification",
                "error",
                "diagnostics"
            };

            if (doNotPersist.Contains(role))
            {
                _logger.LogDebug("Skipping persistence for message {MessageId} with semantic role {Role}", message.Id,
                    role);
                return;
            }

            _logger.LogDebug("Enqueuing persistence for message {MessageId} in session {SessionId} (role={Role})",
                message.Id, sessionId, role);
            await _bgQueue.EnqueueAsync(async _ =>
            {
                using var scope = _scopeFactory.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
                await repo.AppendMessageAsync(sessionId, message);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue background persistence for message {MessageId}.", message?.Id);
        }
    }
}