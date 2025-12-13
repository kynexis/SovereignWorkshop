using System.Text;
using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using SovereignWorkshop.Adapters.Adapters;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Mappers;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Utils;
using SovereignWorkshop.Weaver;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshop.Server.Configuration;
using SovereignWorkshop.Server.Storage;

namespace SovereignWorkshop.Server.Services
{
    // Lightweight ack returned to hub caller
    public sealed record ChatHubAck(Guid SessionId, string? SessionName, string? ClientMessageId);

    /// <summary>
    /// Centralized handler that processes an incoming ClientRequestDto and performs:
    /// - session retrieval/creation
    /// - attachment processing
    /// - broadcasting user message
    /// - enqueuing persistence
    /// - RAG/context synthesis
    /// - building LLM request and calling adapters
    /// - persisting and broadcasting assistant message
    /// This is a direct-purpose refactor of ChatController.Post so Hub can call the same logic.
    /// </summary>
    public class ChatRequestHandler
    {
        private readonly ILLMClient _chatClient;
        private readonly ILogger<ChatRequestHandler> _logger;
        private readonly ISessionRepository _sessionRepo;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<ChatHub> _hub;
        private readonly IAttachmentStore _attachmentStore;
        private readonly IAttachmentProcessor _attachmentProcessor;
        private readonly AttachmentsOptions _attachOpts;
        private readonly IBackgroundTaskQueue _bgQueue;
        private readonly ApplicationDbContext _db;
        // Replaced ICodexService with ILibrarianClient (Librarian service)
        private readonly ILibrarianClient? _librarianClient;
        private readonly IContextWeaver _contextWeaver;
        private readonly IContextSynthesizer _contextSynthesizer;
        private readonly IDiagnosticsService _diagnosticsService;

        public ChatRequestHandler(ILLMClient chatClient, ILogger<ChatRequestHandler> logger,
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
            _librarianClient = serviceProvider.GetService(typeof(ILibrarianClient)) as ILibrarianClient;
            _contextWeaver = contextWeaver;
            _contextSynthesizer = contextSynthesizer;
            _diagnosticsService = diagnosticsService;
        }

        /// <summary>
        /// Processes the full ClientRequestDto and returns a ChatHubAck. The operation will perform
        /// broadcasting and queuing of persistence; it will also call the configured LLM adapter to
        /// generate an assistant reply that is persisted and broadcast.
        /// </summary>
        public async Task<ChatHubAck> ProcessClientRequestAsync(ClientRequestDto clientDto, CancellationToken ct = default)
        {
            if (clientDto == null) throw new ArgumentNullException(nameof(clientDto));

            Guid? sessionId = null;
            if (!string.IsNullOrWhiteSpace(clientDto.sessionId) &&
                Guid.TryParse(clientDto.sessionId, out var parsedFromBody))
            {
                sessionId = parsedFromBody;
            }

            var clientMessageId = string.IsNullOrWhiteSpace(clientDto.clientMessageId) ? null : clientDto.clientMessageId;

            // Retrieve or create session
            SessionEntityDto? sessionDto = null;
            if (sessionId.HasValue && sessionId.Value != Guid.Empty)
            {
                sessionDto = await _sessionRepo.GetByIdAsync(sessionId.Value).ConfigureAwait(false);
            }

            if (sessionDto == null)
            {
                var newInternal = await CreateNewSessionInternalDtoAsync(clientDto.ghostIdentity,
                    id: sessionId.HasValue && sessionId.Value != Guid.Empty ? sessionId.Value : null).ConfigureAwait(false);
                sessionDto = await _sessionRepo.CreateAsync(newInternal).ConfigureAwait(false);
                _logger.LogInformation("Created new session {SessionId} for incoming chat request.", sessionDto.Id);
            }

            var sessionDataDto = sessionDto.SessionData;

            // 1) Process attachments into content parts
            var processedContents = await ProcessAttachmentsAsync(clientDto, sessionDataDto.Id, ct).ConfigureAwait(false);

            // 2) Create user DTO from client DTO and add to in-memory session
            var userDto = CreateUserDto(clientDto, sessionDataDto.Id, clientMessageId, processedContents);
            sessionDataDto.Messages.Add(userDto);

            // 3) Broadcast and persist the user message (persistence is queued)
            await BroadcastUserMessage(userDto, ct).ConfigureAwait(false);
            await EnqueuePersistMessageAsync(sessionDataDto.Id, userDto).ConfigureAwait(false);

            // Determine effective system instruction (session-level preferred)
            string? sessionLevelSystem = sessionDataDto.SystemInstructions?.Trim();
            string? incomingSystem = string.IsNullOrWhiteSpace(clientDto.systemInstructions)
                ? null
                : clientDto.systemInstructions.Trim();
            var effectiveSystemInstruction = sessionLevelSystem ?? incomingSystem;

            if (!string.IsNullOrWhiteSpace(incomingSystem) &&
                !string.Equals(incomingSystem, sessionLevelSystem, StringComparison.Ordinal))
            {
                try
                {
                    var updateSucceeded =
                        await _sessionRepo.UpdateSystemInstructionsAsync(sessionDataDto.Id, incomingSystem).ConfigureAwait(false);
                    if (updateSucceeded)
                    {
                        sessionDataDto.SystemInstructions = incomingSystem;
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

            // RAG: Retrieve context from Codex and process it with ContextSynthesizer
            var userMessageText =
                string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());
            List<string>? rawRetrievedContextChunks = null;
            string processedContext = string.Empty;

            // Gather attachment descriptions early (inline from recent in-memory messages + persisted DB descriptions).
            // This ensures attachment descriptions are available to the synthesizer even when RAG retrieval returns no chunks.
            var inlineAttachmentDescriptions = sessionDataDto.Messages
                .SelectMany(m => m.Contents ?? Enumerable.Empty<ServerMessageContentPart>())
                .Where(p => !string.IsNullOrWhiteSpace(p.Description))
                .Select(p => p.Description!.Trim())
                .ToList();

            var persistedAttachmentDescriptions = _db.Attachments
                .Where(a => a.SessionId == sessionDataDto.Id && !string.IsNullOrWhiteSpace(a.Description))
                .Select(a => a.Description!.Trim())
                .ToList();

            var combinedAttachmentDescriptions = inlineAttachmentDescriptions
                .Concat(persistedAttachmentDescriptions)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            
            if (sessionDataDto.CollectionId.HasValue && _librarianClient != null)
            {
                try
                {
                    // Build a safe TopK value from model settings (do not directly rely on nested properties that might be null).
                    // Determine TopK heuristically from client settings (prefer contextSynthesis.maxOutputTokens, fall back to prompt.maxTokens).
                    int topK = 5;
                    var tryMaxOut = clientDto.modelSettings?.contextSynthesis?.maxOutputTokens ??
                                    clientDto.modelSettings?.prompt?.maxTokens;
                    if (tryMaxOut.HasValue && tryMaxOut.Value > 0)
                    {
                        topK = Math.Min(10, Math.Max(1, tryMaxOut.Value / 100));
                    }

                    // Determine min relevance: prefer clientModelSettings.minRelevanceScore (top-level client field),
                    // fall back to contextSynthesis.minRelevanceScore if present.
                    double? minRelevance = clientDto.modelSettings?.minRelevanceScore;
                    // ?? clientDto.modelSettings?.contextSynthesis?.minRelevanceScore; //TODO: uncomment when we have a default value for this

                    var retrieveReq = new RetrieveRequest
                    {
                        // Use CollectionName when calling Librarian; Librarian maps names or ids internally.
                        CollectionName = sessionDataDto.CachedCollectionName ?? sessionDataDto.CollectionId?.ToString(),
                        Query = userMessageText,
                        MinRelevanceScore = minRelevance,
                        TopK = topK
                    };

                    _logger.LogInformation("sessionDataDto.CollectionId: {CollectionId}", sessionDataDto.CollectionId);
                    var retrieveResp = await _librarianClient.RetrieveAsync(retrieveReq, ct).ConfigureAwait(false);
                    _logger.LogInformation("retrieveResp?.Contexts?.Count: {ContextCount}", retrieveResp?.Contexts?.Count);
                    if (retrieveResp?.Contexts != null && retrieveResp.Contexts.Any())
                    {
                        // Map retrieved contexts (plain strings) to the list expected by the synthesizer
                        rawRetrievedContextChunks = retrieveResp.Contexts
                            .Where(c => !string.IsNullOrWhiteSpace(c))
                            .Select(c => c.Trim())
                            .ToList();
                        
                        _logger.LogInformation("rawRetrievedContextChunks.Count: {ChunkCount}", rawRetrievedContextChunks.Count);

                        if (rawRetrievedContextChunks.Any())
                        {
                            var mappedModelSettings = ModelSettingsMapper.Map(clientDto.modelSettings);
                            processedContext = await _contextSynthesizer.ProcessAndInjectContextAsync(
                                    rawRetrievedContextChunks,
                                    combinedAttachmentDescriptions, // use earlier combined list
                                    userMessageText,
                                    sessionDataDto.Messages, mappedModelSettings, ct)
                                .ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("Librarian retrieval timed out for session {SessionId}. Continuing without retrieved context.", sessionDataDto.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Librarian retrieval failed for session {SessionId}. Continuing without retrieved context.", sessionDataDto.Id);
                }
            }

            // If no raw retrieved chunks were found but we do have attachment descriptions, synthesize context from attachments alone.
            if ((rawRetrievedContextChunks == null || !rawRetrievedContextChunks.Any()) &&
                combinedAttachmentDescriptions.Any())
            {
                try
                {
                    var mappedModelSettings = ModelSettingsMapper.Map(clientDto.modelSettings);
                    processedContext = await _contextSynthesizer.ProcessAndInjectContextAsync(
                        new List<string>(), // no retrieved chunks
                        combinedAttachmentDescriptions,
                        userMessageText,
                        sessionDataDto.Messages, mappedModelSettings, ct).ConfigureAwait(false);
                    _logger.LogInformation("ContextSynthesizer produced context from attachments-only: {Length} chars",
                        processedContext?.Length ?? 0);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Attachment-only synthesis failed for session {SessionId}; continuing without synthesized context.",
                        sessionDataDto.Id);
                }
            }

            _logger.LogInformation("Processed context: {ProcessedContext}", processedContext);
            _diagnosticsService.LogRagOperation(new RagOperationDto
            {
                UserQuery = userMessageText,
                RawChunks = rawRetrievedContextChunks ?? new List<string>(),
                ProcessedContext = processedContext
            });

            // Build the LLM request from the client DTO (with effective system instructions)
            var clientDtoEffective = clientDto with { systemInstructions = effectiveSystemInstruction };
            var llmRequest =
                LLMRequestBuilder.BuildFromClientDto(clientDtoEffective, sessionDataDto.Messages, processedContext,
                    overrides: null);

            _logger.LogDebug("LLM Request History (count={Count}): {@LlmRequestHistory}", llmRequest.History.Count,
                llmRequest.History);

            // Persist synthesized system context if injected and not already persisted
            try
            {
                if (!string.IsNullOrWhiteSpace(processedContext))
                {
                    var markerContent = $"[Retrieved Context]\n{processedContext.Trim()}";
                    var injectedInHistory = llmRequest.History.Any(h =>
                        string.Equals(h.Role ?? string.Empty, "system", StringComparison.OrdinalIgnoreCase)
                        && string.Equals((h.Content ?? string.Empty).Trim(), markerContent,
                            StringComparison.OrdinalIgnoreCase));

                    _logger.LogInformation("injectedInHistory: {InjectedInHistory}", injectedInHistory);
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
                                IsTransient = true,
                                DoNotSummarize = true,
                                IsForModel = true,
                                ClientMessageId = null,
                                CreatedUtc = DateTime.UtcNow
                            };

                            sessionDataDto.Messages.Add(systemMsg);
                            await EnqueuePersistMessageAsync(sessionDataDto.Id, systemMsg).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to persist synthesized system context for session {SessionId}",
                    sessionDataDto.Id);
            }

            // Call the LLM client and build assistant DTO
            ServerMessage assistantDto;
            bool streamingHandled = false;
            try
            {
                // If the request explicitly requested streaming, use the adapter streaming API and relay deltas via SignalR.
                if (llmRequest.ModelSettings?.Prompt?.Stream == true)
                {
                    // Create a distinct clientMessageId for the assistant placeholder to avoid colliding
                    // with the user's optimistic message id. We will persist the final assistant message
                    // with the original clientMessageId (if provided) so the client can reconcile.
                    var assistantClientMessageId = clientMessageId != null ? $"assistant-{clientMessageId}" : $"assistant-{Guid.NewGuid():N}";
                    var tempAssistant = new ServerMessage
                    {
                        Id = Guid.NewGuid(),
                        SessionId = sessionDataDto.Id,
                        SemanticRole = "Assistant",
                        Contents = new List<ServerMessageContentPart> { new(string.Empty) },
                        GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                        // Make placeholder visible in primary chat UI while streaming.
                        // Assistant messages should not be transient per client display rules.
                        IsTransient = false,
                        // Assistant messages are part of model history and should be considered for RAG/summarization.
                        DoNotSummarize = false,
                        IsForModel = true,
                        // Use the assistant-scoped client message id to receive partials without clobbering the user's optimistic id
                        ClientMessageId = assistantClientMessageId,
                        CreatedUtc = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc)
                    };

                    // Add to in-memory history so we can update or persist later
                    sessionDataDto.Messages.Add(tempAssistant);
                    // Broadcast placeholder so clients can render now
                    await _hub.Clients.All.SendAsync("MessageAdded", tempAssistant, sessionDataDto.Id.ToString(), assistantClientMessageId, ct).ConfigureAwait(false);

                    var buffer = new System.Text.StringBuilder();

                    // Call adapter streaming method. The adapter will call onDelta for each incremental token/string.
                    await ((LlamaServerAdapter)_chatClient).StreamResponseAsync(
                        llmRequest,
                        // onDelta: broadcast partial token(s) to clients
                        async (delta) =>
                        {
                            try
                            {
                                buffer.Append(delta);
                                // Broadcast a lightweight partial event. UI should update message display by clientMessageId.
                                await _hub.Clients.All.SendAsync("MessagePartial", sessionDataDto.Id.ToString(), assistantClientMessageId, delta).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug(ex, "Failed to broadcast stream delta.");
                            }
                        },
                        // onComplete: final assembled text; persist final assistant message and broadcast
                        async (finalText) =>
                        {
                            try
                            {
                                // Create the persisted assistant message using the ORIGINAL clientMessageId (if any)
                                // so the client can reconcile optimistic user messages with server responses.
                                assistantDto = CreateAssistantDto(sessionDataDto.Id, finalText,
                                    sessionDataDto.CurrentGhostIdentity);
                                // IMPORTANT: give the final assistant message the same assistant-scoped clientMessageId
                                // (not the user's clientMessageId). This prevents replacing the user's optimistic bubble.
                                assistantDto = assistantDto with { ClientMessageId = assistantClientMessageId };

                                // Remove placeholder by matching the assistant-scoped clientMessageId
                                var placeholder = sessionDataDto.Messages.FirstOrDefault(m =>
                                    m.ClientMessageId == assistantClientMessageId);
                                if (placeholder != null) sessionDataDto.Messages.Remove(placeholder);
                                sessionDataDto.Messages.Add(assistantDto);

                                await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);
                                // Broadcast final message
                                await _hub.Clients.All.SendAsync("MessageAdded", assistantDto, sessionDataDto.Id.ToString(), assistantDto.ClientMessageId, ct).ConfigureAwait(false);
                                // Mark streaming handled so the outer "post-process/broadcast" does not run again below.
                                streamingHandled = true;
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Failed handling final streamed assistant text.");
                            }
                        },
                        ct).ConfigureAwait(false);

                    // After streaming path completes, return ack below using clientMessageId
                    assistantDto = sessionDataDto.Messages.LastOrDefault(m => string.Equals(m.SemanticRole, "Assistant", StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    // Non-streaming default path (unchanged)
                    if (_chatClient is GeminiClientAdapter geminiAdapter)
                    {
                        assistantDto = await geminiAdapter.GetAssistantServerMessageAsync(
                            llmRequest,
                            sessionDataDto.Id,
                            sessionDataDto.CurrentGhostIdentity,
                            clientMessageId,
                            ct).ConfigureAwait(false);
                    }
                    else if (_chatClient is VertexClientAdapter vertexAdapter)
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
                        var chatResponse = await _chatClient.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                        assistantDto = CreateAssistantDto(sessionDataDto.Id, chatResponse.Content,
                            sessionDataDto.CurrentGhostIdentity);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Chat client call failed.");
                // Broadcast an error message to caller and return ack with session info.
                var errMsg = new ServerMessage
                {
                    Id = Guid.NewGuid(),
                    SessionId = sessionDataDto.Id,
                    SemanticRole = "error",
                    Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart("Chat client call failed") },
                    GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                    CreatedUtc = DateTime.UtcNow,
                    ClientMessageId = clientMessageId
                };

                await EnqueuePersistMessageAsync(sessionDataDto.Id, errMsg).ConfigureAwait(false);
                try
                {
                    await _hub.Clients.All.SendAsync("MessageAdded", errMsg, sessionDataDto.Id.ToString(), clientMessageId, ct).ConfigureAwait(false);
                }
                catch
                {
                    // best-effort
                }

                return new ChatHubAck(sessionDataDto.Id, sessionDataDto.Name, clientMessageId);
            }

            // Process and persist the assistant's response
            if (assistantDto != null)
            {
                var assistantText = string.Join(" ", assistantDto.Contents.Select(c => c.Text));
                sessionDataDto.Messages.Add(assistantDto);
                await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);
                try
                {
                    await _hub.Clients.All.SendAsync("MessageAdded", assistantDto, sessionDataDto.Id.ToString(),
                        assistantDto.ClientMessageId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Broadcasting assistant message via SignalR failed.");
                }

                // Optionally trigger ContextWeaver based on token count
                const int weaverTokenThreshold = 40_000;
                try
                {
                    var currentSessionTokenCount =
                        await _chatClient.CountTokensForMessagesAsync(sessionDataDto.Messages,
                            sessionDataDto.Id.ToString(), ct).ConfigureAwait(false);
                    if (currentSessionTokenCount > weaverTokenThreshold)
                    {
                        _logger.LogInformation(
                            "Session {SessionId} token count ({TokenCount}) exceeded threshold ({Threshold}). Triggering ContextWeaver to archive 10k tokens.",
                            sessionDataDto.Id, currentSessionTokenCount, weaverTokenThreshold);

                        // Persist archived lines into ApplicationDbContext as JSON lines and then remove from in-memory history.
                        await _contextWeaver.TriggerWeaveInBackgroundAsync(
                            sessionDataDto.Messages,
                            sessionDataDto.Id.ToString(),
                            async (archivedMessages, summary, archivedTokenCount) =>
                            {
                                try
                                {
                                    // Persist archived messages as JSON lines into ArchiveVolume/ArchiveLine
                                    if (archivedMessages != null && archivedMessages.Count > 0)
                                    {
                                        // Create and persist the volume first so we have an Id to reference for lines.
                                        var volume = new ArchiveVolumeDto
                                        {
                                            Id = Guid.NewGuid(),
                                            ConversationId = sessionDataDto.Id.ToString(),
                                            CreatedUtc = DateTime.UtcNow
                                        };

                                        _db.ArchiveVolumes.Add(volume);
                                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

                                        int seq = 0;
                                        foreach (var msg in archivedMessages)
                                        {
                                            var jsonLine = System.Text.Json.JsonSerializer.Serialize(new
                                            {
                                                SemanticRole = msg.SemanticRole,
                                                CreatedUtc = msg.CreatedUtc,
                                                Contents = msg.Contents?.Select(c => new { c.Text, c.MediaType, c.AttachmentId })
                                            });

                                            var line = new ArchiveLineDto
                                            {
                                                Id = Guid.NewGuid(),
                                                VolumeId = volume.Id,
                                                Sequence = seq,
                                                JsonLine = jsonLine,
                                                CreatedUtc = DateTime.UtcNow
                                            };
                                            _db.ArchiveLines.Add(line);
                                        }
                                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

                                        // Persisted archive volume/lines locally. The Weaver (local) will summarize and call Librarian.Intake.
                                        _logger.LogDebug("Persisted archive volume {VolumeId} with {LineCount} lines; Weaver will summarize and call Librarian intake if configured.", volume.Id, archivedMessages.Count);
                                    }

                                    // Remove archived messages from in-memory session after persisting
                                    foreach (var msg in archivedMessages)
                                    {
                                        sessionDataDto.Messages.Remove(msg);
                                    }

                                    _logger.LogInformation(
                                        "ContextWeaver callback: Persisted and removed {Count} messages from active session history for session {SessionId}.",
                                        archivedMessages.Count, sessionDataDto.Id);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex, "Failed to persist archived messages for session {SessionId}.", sessionDataDto.Id);
                                }

                                return;
                            },
                            targetTokenBudget: 10_000,
                            ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Error checking token count or triggering ContextWeaver for session {SessionId}.",
                        sessionDataDto.Id);
                }

                return new ChatHubAck(sessionDataDto.Id, sessionDataDto.Name, clientMessageId);
            }

            _logger.LogWarning("Chat response contained no candidates for session {SessionId}.", sessionDataDto.Id);
            return new ChatHubAck(sessionDataDto.Id, sessionDataDto.Name, clientMessageId);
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
            }).ConfigureAwait(false);
        }

        private async Task<List<ServerMessageContentPart>> ProcessAttachmentsAsync(
            ClientRequestDto clientDto, Guid sessionId, CancellationToken ct)
        {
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
                CreatedUtc = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc),
                ClientMessageId = null
            };
        }

        private async Task BroadcastUserMessage(ServerMessage user, CancellationToken ct)
        {
            try
            {
                await _hub.Clients.All.SendAsync("MessageAdded", user, user.SessionId.ToString(), user.ClientMessageId,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Broadcasting user message via SignalR failed.");
            }
        }

        /// <summary>
        /// Enqueue message persistence (same policy as prior code).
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

                var doNotPersist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "notification",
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
                await _bgQueue.EnqueueScopedAsync(async (sp, ct) =>
                {
                    var repo = sp.GetRequiredService<ISessionRepository>();
                    await repo.AppendMessageAsync(sessionId, message);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enqueue background persistence for message {MessageId}.", message?.Id);
            }
        }
    }
}