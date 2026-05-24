using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Utils;
using SovereignWorkshop.Weaver.Api.Interfaces;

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
        private readonly ILibrarianClient? _librarianClient;
        private readonly IWeaverApiClient? _weaverApiClient;
        private readonly IContextWeaver _contextWeaver;
        private readonly IContextSynthesizer _contextSynthesizer;
        private readonly IDiagnosticsService _diagnosticsService;
        private readonly IMcpService _mcpService;
        private readonly ToolRegistryService _toolRegistryService;
        private readonly ISessionSummarizer _sessionSummarizer;
        private readonly LlmSettings _llmSettings;
        private readonly WorkshopModeService _workshopModeService;

        private static readonly Regex ToolCallRegex =
            new(@"<tool_code>(.*?)</tool_code>", RegexOptions.Singleline | RegexOptions.Compiled);


        public ChatRequestHandler(
            ILLMClient chatClient,
            ILogger<ChatRequestHandler> logger,
            ISessionRepository sessionRepo, IHubContext<ChatHub> hub,
            IAttachmentStore attachmentStore, AttachmentsOptions attachOpts, IBackgroundTaskQueue bgQueue,
            IServiceScopeFactory scopeFactory, ApplicationDbContext db, IServiceProvider serviceProvider,
            IContextWeaver contextWeaver, IContextSynthesizer contextSynthesizer,
            IDiagnosticsService diagnosticsService,
            IAttachmentProcessor attachmentProcessor,
            IMcpService mcpService,
            ToolRegistryService toolRegistryService,
            ISessionSummarizer sessionSummarizer,
            LlmSettings llmSettings,
            ILibrarianClient? librarianClient,
            IWeaverApiClient? weaverApiClient,
            WorkshopModeService workshopModeService)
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
            _weaverApiClient = weaverApiClient ?? throw new ArgumentNullException(nameof(weaverApiClient));
            _contextWeaver = contextWeaver;
            _contextSynthesizer = contextSynthesizer;
            _diagnosticsService = diagnosticsService;
            _mcpService = mcpService;
            _toolRegistryService = toolRegistryService;
            _sessionSummarizer = sessionSummarizer;
            _llmSettings = llmSettings;
            _workshopModeService = workshopModeService;
        }

        /// <summary>
        /// Processes the full ClientRequestDto and returns a ChatHubAck. The operation will perform
        /// broadcasting and queuing of persistence; it will also call the configured LLM adapter to
        /// generate an assistant reply that is persisted and broadcast.
        /// </summary>
        public async Task<ChatHubAck> ProcessClientRequestAsync(ClientRequestDto clientDto,
            CancellationToken ct = default)
        {
            if (clientDto == null) throw new ArgumentNullException(nameof(clientDto));

            Guid? sessionId = null;
            if (!string.IsNullOrWhiteSpace(clientDto.sessionId) &&
                Guid.TryParse(clientDto.sessionId, out var parsedFromBody))
            {
                sessionId = parsedFromBody;
            }

            var clientMessageId =
                string.IsNullOrWhiteSpace(clientDto.clientMessageId) ? null : clientDto.clientMessageId;

            // Retrieve or create session
            SessionEntityDto? sessionDto = null;
            if (sessionId.HasValue && sessionId.Value != Guid.Empty)
            {
                sessionDto = await _sessionRepo.GetByIdAsync(sessionId.Value).ConfigureAwait(false);
            }

            if (sessionDto == null)
            {
                var newInternal = await CreateNewSessionInternalDtoAsync(clientDto.ghostIdentity,
                        id: sessionId.HasValue && sessionId.Value != Guid.Empty ? sessionId.Value : null)
                    .ConfigureAwait(false);
                sessionDto = await _sessionRepo.CreateAsync(newInternal).ConfigureAwait(false);
                _logger.LogInformation("Created new session {SessionId} for incoming chat request.", sessionDto.Id);
            }

            var sessionDataDto = sessionDto.SessionData;

            // 1) Process attachments into content parts
            var processedContents =
                await ProcessAttachmentsAsync(clientDto, sessionDataDto.Id, ct).ConfigureAwait(false);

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
                        await _sessionRepo.UpdateSystemInstructionsAsync(sessionDataDto.Id, incomingSystem)
                            .ConfigureAwait(false);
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
                .SelectMany(m => m.Contents)
                .Where(p => !string.IsNullOrWhiteSpace(p.Description))
                .Select(p => p.Description!.Trim())
                .ToList();

            var persistedAttachmentDescriptions = _db.Attachments
                .Where(a => a.SessionId == sessionDataDto.Id && !string.IsNullOrWhiteSpace(a.Description))
                .Select(a => a.Description!.Trim())
                .ToList();

            // Debug logging: show whether descriptions are available in-memory and in DB
            _logger.LogDebug(
                "Attachment descriptions: inlineCount={InlineCount}, persistedCount={PersistedCount} for session {SessionId}",
                inlineAttachmentDescriptions.Count, persistedAttachmentDescriptions.Count, sessionDataDto.Id);
            if (inlineAttachmentDescriptions.Any())
            {
                _logger.LogDebug("Inline attachment description sample (first): {Sample}",
                    inlineAttachmentDescriptions.First()
                        .Substring(0, Math.Min(200, inlineAttachmentDescriptions.First().Length)));
            }

            if (persistedAttachmentDescriptions.Any())
            {
                _logger.LogDebug("Persisted attachment description sample (first): {Sample}",
                    persistedAttachmentDescriptions.First()
                        .Substring(0, Math.Min(200, persistedAttachmentDescriptions.First().Length)));
            }

            var combinedAttachmentDescriptions = inlineAttachmentDescriptions
                .Concat(persistedAttachmentDescriptions)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Debug: show combined list stats
            _logger.LogDebug(
                "Combined attachment descriptions count after dedupe: {CombinedCount} for session {SessionId}",
                combinedAttachmentDescriptions.Count, sessionDataDto.Id);
            if (combinedAttachmentDescriptions.Any())
            {
                _logger.LogDebug("Combined attachment description sample (first): {Sample}",
                    combinedAttachmentDescriptions.First()
                        .Substring(0, Math.Min(200, combinedAttachmentDescriptions.First().Length)));
            }

            // --- RAG & Context Synthesis Logic (Refactored) ---

            // 1. Gather Linked Collections
            var session = await _db.Sessions.Include(s => s.CollectionLinks)
                .FirstOrDefaultAsync(s => s.Id == sessionDataDto.Id, ct);
            var linkedCollectionNames = new List<string>();
            if (session != null)
            {
                // Always add session collection
                linkedCollectionNames.Add($"session_{sessionDataDto.Id}");

                // Add Primary Linked Collection (if exists)
                if (session.CollectionId.HasValue && !string.IsNullOrWhiteSpace(session.CachedCollectionName))
                {
                    if (!linkedCollectionNames.Contains(session.CachedCollectionName))
                        linkedCollectionNames.Add(session.CachedCollectionName);
                }

                // Add all explicitly linked collections
                foreach (var link in session.CollectionLinks)
                {
                    var identifier = link.CollectionId.ToString();
                    if (!linkedCollectionNames.Contains(identifier))
                        linkedCollectionNames.Add(identifier);
                }
            }

            // 2. Prepare Attachment Descriptions (Already done above, just using the variable)
            // combinedAttachmentDescriptions is already populated from inline + DB

            // 3. Execute Synthesis Pipeline (Sequential Fallback)
            // We will accumulate context in 'processedContext'.
            // We prioritize Weaver (System B) -> Librarian (Direct) -> Attachments (Local).

            bool contextInjected = false;

            // A. Try System B (Weaver API) - Retrieve + Synthesize in one go
            if (_weaverApiClient != null && !contextInjected)
            {
                try
                {
                    var synthReq = new SynthRequest
                    {
                        RetrievedChunks = null, // Let Weaver handle retrieval
                        AttachmentDescriptions =
                            null, // Weaver handles attachments via Librarian if needed, or we pass them later
                        UserQuery = userMessageText,
                        SessionId = sessionDataDto.Id.ToString(),
                        CollectionNames = linkedCollectionNames,
                        ModelSettings = ModelSettingsMapper.Map(clientDto.modelSettings)
                    };

                    // Add recent context
                    var recent = sessionDataDto.Messages
                        .Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase) &&
                                    !m.IsTransient)
                        .Reverse().Take(2)
                        .Select(m =>
                            string.Join(" ", m.Contents?.Select(c => c.Text) ?? Enumerable.Empty<string>()).Trim())
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                    if (recent.Any()) synthReq = synthReq with { RecentMessages = recent };

                    var synthResp = await _weaverApiClient.SynthesizeContextAsync(synthReq, ct).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(synthResp.SynthesizedContext))
                    {
                        processedContext = synthResp.SynthesizedContext;
                        _logger.LogInformation("Weaver (System B) synthesized context (len={Len})",
                            processedContext.Length);
                        contextInjected = true;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Weaver API failed. Falling back to Librarian/Local synthesis.");
                }
            }

            // B. Fallback: Direct Librarian Retrieval + Local Synthesis
            // Only run if Weaver failed or returned nothing
            if (_librarianClient != null && !contextInjected)
            {
                try
                {
                    // Determine TopK and MinRelevance
                    int topK = 5;
                    var tryMaxOut = clientDto.modelSettings?.contextSynthesis?.maxOutputTokens ??
                                    clientDto.modelSettings?.prompt?.maxTokens;
                    if (tryMaxOut.HasValue && tryMaxOut.Value > 0)
                        topK = Math.Min(10, Math.Max(1, tryMaxOut.Value / 100));

                    double? minRelevance = clientDto.modelSettings?.minRelevanceScore;

                    // Retrieve from Librarian
                    var retrieveReq = new RetrieveRequest
                    {
                        Query = userMessageText,
                        TopK = topK,
                        MinRelevanceScore = minRelevance,
                        CollectionNames = linkedCollectionNames
                    };

                    var retrieveResp = await _librarianClient.RetrieveAsync(retrieveReq, ct).ConfigureAwait(false);

                    if (retrieveResp != null && retrieveResp.Contexts.Any())
                    {
                        // Synthesize locally using the retrieved chunks
                        processedContext = await _contextSynthesizer.ProcessAndInjectContextAsync(
                            retrieveResp.Contexts,
                            combinedAttachmentDescriptions, // Include attachments here too
                            userMessageText,
                            sessionDataDto.Messages,
                            sessionDataDto.Id,
                            linkedCollectionNames,
                            ModelSettingsMapper.Map(clientDto.modelSettings), ct).ConfigureAwait(false);

                        if (!string.IsNullOrWhiteSpace(processedContext))
                        {
                            _logger.LogInformation("Librarian + Local Synthesizer produced context (len={Len})",
                                processedContext.Length);
                            contextInjected = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Librarian retrieval failed. Falling back to Attachments-only.");
                }
            }

            // C. Fallback: Attachments Only (if no RAG context found)
            if (!contextInjected && combinedAttachmentDescriptions.Any())
            {
                try
                {
                    processedContext = await _contextSynthesizer.ProcessAndInjectContextAsync(
                        new List<string>(), // No chunks
                        combinedAttachmentDescriptions,
                        userMessageText,
                        sessionDataDto.Messages,
                        sessionDataDto.Id,
                        linkedCollectionNames,
                        ModelSettingsMapper.Map(clientDto.modelSettings), ct).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(processedContext))
                    {
                        _logger.LogInformation("Attachment-only synthesis produced context (len={Len})",
                            processedContext.Length);
                        contextInjected = true;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Attachment-only synthesis failed.");
                }
            }

            // 4. Inject into History (If we have context)
            if (contextInjected && !string.IsNullOrWhiteSpace(processedContext))
            {
                var systemInjection = new ServerMessage
                {
                    Id = Guid.NewGuid(),
                    SessionId = sessionDataDto.Id,
                    SemanticRole = (_llmSettings?.UseDeveloperRole ?? false) ? "Developer" : "System",
                    Contents = new List<ServerMessageContentPart> { new(processedContext) },
                    GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                    CreatedUtc = DateTime.UtcNow,
                    DoNotSummarize = true,
                    IsTransient = false,
                    ClientMessageId = null
                };

                // Add to in-memory history IMMEDIATELY
                sessionDataDto.Messages.Add(systemInjection);

                // Persist asynchronously (non-blocking)
                await EnqueuePersistMessageAsync(sessionDataDto.Id, systemInjection).ConfigureAwait(false);

                _logger.LogInformation("Context injected into session history for {SessionId}.", sessionDataDto.Id);

                // Log Diagnostics
                _diagnosticsService.LogRagOperation(new RagOperationDto
                {
                    UserQuery = userMessageText,
                    RawChunks = new List<string> { "Context retrieved and synthesized" }, // Simplified for log
                    ProcessedContext = processedContext
                });
            }
            else if (!contextInjected)
            {
                _logger.LogDebug("No context synthesized for session {SessionId}. Proceeding with base conversation.",
                    sessionDataDto.Id);
            }

            // --- Agentic Loop ---
            // At this point, sessionDataDto.Messages is fully populated with the injected context (if any).
            // The LLMRequestBuilder will see the full history.
            ServerMessage? assistantDto = null;
            const int maxTurns = 5;
            int turn = 0;

            // The history for the agentic loop will be a mutable list of LLMMessages
            // Choose the tool representation based on runtime WorkshopModeService (Qwen3 vs GPT-OSS/OpenAI-style)
            string toolsXml = string.Empty;
            string? functionDefinitionsJson = null;
            if (_workshopModeService.CurrentMode == WorkshopMode.Mode2)
            {
                // Mode2 -> GPT-OSS / OpenAI-style function definitions
                functionDefinitionsJson = _toolRegistryService.GetFunctionDefinitionsForOpenAi();
            }
            else
            {
                // Mode1/3 -> Qwen3-style tool block
                toolsXml = _toolRegistryService.GetToolsForSystemPrompt();
            }

            var llmRequest = LLMRequestBuilder.BuildFromClientDto(
                clientDto with { systemInstructions = effectiveSystemInstruction },
                sessionDataDto.Messages,
                processedContext,
                toolsXml,
                overrides: null,
                useDeveloperRole: _llmSettings?.UseDeveloperRole ?? false);

            // If the target model uses OpenAI/GPT-OSS function calling, attach the functionDefinitions to
            // the request object or send to the adapter layer; LLMRequestBuilder can be extended to support it.
            if (!string.IsNullOrWhiteSpace(functionDefinitionsJson))
            {
                // Example: attach to LLMRequest.Metadata or a dedicated property depending on your ILLMClient impl.
                llmRequest.FunctionDefinitionsJson = functionDefinitionsJson;
            }

            while (turn < maxTurns)
            {
                turn++;
                _logger.LogInformation("Agentic loop turn {Turn}", turn);

                LLMResponse llmResponse;
                try
                {
                    llmResponse = await _chatClient.GetResponseAsync(llmRequest, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Chat client call failed during agentic loop turn {Turn}.", turn);
                    var errMsg = new ServerMessage
                    {
                        Id = Guid.NewGuid(),
                        SessionId = sessionDataDto.Id,
                        SemanticRole = "error",
                        Contents = new List<ServerMessageContentPart> { new("Chat client call failed.") },
                        GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                        CreatedUtc = DateTime.UtcNow,
                        ClientMessageId = clientMessageId
                    };
                    await EnqueuePersistMessageAsync(sessionDataDto.Id, errMsg).ConfigureAwait(false);
                    await _hub.Clients.All.SendAsync("MessageAdded", errMsg, sessionDataDto.Id.ToString(),
                        clientMessageId, ct);
                    return new ChatHubAck(sessionDataDto.Id, sessionDataDto.Name, clientMessageId);
                }

                var toolMatch = ToolCallRegex.Match(llmResponse.Content);
                if (toolMatch.Success)
                {
                    var toolCallContent = toolMatch.Groups[1].Value;
                    _logger.LogInformation("Detected Qwen3 tool call: {ToolCallContent}", toolCallContent);

                    try
                    {
                        // Add assistant's thought process (the tool call itself) to history
                        llmRequest.History.Add(new LLMMessage
                            { Role = "assistant", Content = llmResponse.Content });

                        // Assuming toolCallContent is a JSON object for a single tool call
                        var toolCall = JObject.Parse(toolCallContent);
                        var toolName = toolCall["name"]?.ToString();
                        var toolArgs = toolCall["arguments"]?.ToString() ?? "{}";

                        if (string.IsNullOrWhiteSpace(toolName))
                        {
                            throw new InvalidOperationException("Tool name is missing from tool call.");
                        }

                        // Execute tool
                        var toolResult = await _mcpService.ExecuteToolAsync(toolName, toolArgs, ct);
                        _logger.LogInformation("Tool {ToolName} executed with result: {ToolResult}", toolName,
                            toolResult);

                        // Add tool result to history for the next turn
                        var toolResponseMessage = new LLMMessage
                        {
                            Role = "user", // Qwen3 expects tool responses in the 'user' role
                            Content = $"<tool_response_code>{toolResult}</tool_response_code>"
                        };
                        llmRequest.History.Add(toolResponseMessage);

                        // Continue the loop to let the agent process the tool result
                        continue;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to parse or execute tool call: {ToolCallContent}",
                            toolCallContent);
                        assistantDto = CreateAssistantDto(sessionDataDto.Id,
                            $"I failed to use a tool. Error: {ex.Message}", sessionDataDto.CurrentGhostIdentity);
                        break; // Exit loop on tool error
                    }
                }
                else
                {
                    // No tool call, this is the final answer.
                    // Detect analysis/final markers emitted by gpt-oss-style templates and split if present.
                    var content = llmResponse.Content ?? string.Empty;
                    const string analysisStart = "<|start|>assistant<|channel|>analysis<|message|>";
                    const string analysisEnd = "<|end|>";
                    const string finalStart = "<|start|>assistant<|channel|>final<|message|>";

                    var aStart = content.IndexOf(analysisStart, StringComparison.Ordinal);
                    var aEnd = aStart >= 0
                        ? content.IndexOf(analysisEnd, aStart + analysisStart.Length, StringComparison.Ordinal)
                        : -1;
                    var fStart = content.IndexOf(finalStart, StringComparison.Ordinal);

                    if (aStart >= 0 && aEnd > aStart && fStart >= 0)
                    {
                        // Extract analysis and final pieces
                        var analysisText = content.Substring(aStart + analysisStart.Length,
                            aEnd - (aStart + analysisStart.Length)).Trim();
                        var finalText = content.Substring(fStart + finalStart.Length).Trim();

                        // 1) Broadcast a transient diagnostics message for analysis (visible in UI when developer/diagnostics enabled).
                        var analysisMsg = new ServerMessage
                        {
                            Id = Guid.NewGuid(),
                            SessionId = sessionDataDto.Id,
                            SemanticRole = "diagnostics",
                            Contents = new List<ServerMessageContentPart> { new(analysisText) },
                            GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                            CreatedUtc = DateTime.UtcNow,
                            ClientMessageId = null,
                            IsForModel = false, // do not include in future model history
                            IsTransient = true,
                            DoNotSummarize = true
                        };

                        // enqueue persistence (will skip due to IsTransient/doNotPersist) and broadcast immediately
                        sessionDataDto.Messages.Add(analysisMsg);
                        await EnqueuePersistMessageAsync(sessionDataDto.Id, analysisMsg).ConfigureAwait(false);
                        try
                        {
                            await _hub.Clients.All.SendAsync("MessageAdded", analysisMsg,
                                    sessionDataDto.Id.ToString(), analysisMsg.ClientMessageId, ct)
                                .ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug(ex, "Failed to broadcast analysis transient message.");
                        }

                        // 2) Use finalText for the persisted assistant message (no markers)
                        assistantDto = CreateAssistantDto(sessionDataDto.Id, finalText,
                            sessionDataDto.CurrentGhostIdentity);
                    }
                    else
                    {
                        // No markers found or malformed -> fallback: store full content as assistant text
                        assistantDto = CreateAssistantDto(sessionDataDto.Id, content,
                            sessionDataDto.CurrentGhostIdentity);
                    }

                    break; // Exit loop
                }
            }

            if (assistantDto == null)
            {
                _logger.LogWarning("Agentic loop finished after {MaxTurns} turns without a final answer.",
                    maxTurns);
                assistantDto = CreateAssistantDto(sessionDataDto.Id,
                    "I seem to be stuck in a loop of using tools. I will stop for now.",
                    sessionDataDto.CurrentGhostIdentity);
            }

            // --- End Agentic Loop ---

            // Note: The old streaming logic is removed in favor of the agentic loop.
            // A new streaming implementation would need to be designed around the agent's turn-based nature.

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
                const int weaverTokenThreshold = 90_000;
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
                                    if (archivedMessages != null && archivedMessages.Count > 0)
                                    {
                                        // Build an in-memory ArchiveVolumeDto (do NOT persist locally).
                                        var volume = new ArchiveVolumeDto
                                        {
                                            Id = Guid.NewGuid(),
                                            ConversationId = sessionDataDto.Id.ToString(),
                                            CreatedUtc = DateTime.UtcNow,
                                            Lines = archivedMessages.Select((msg, idx) =>
                                                new ArchiveLineDto
                                                {
                                                    Id = Guid.NewGuid(),
                                                    VolumeId = Guid
                                                        .Empty, // no server DB id; Librarian will assign its own
                                                    Sequence = idx + 1,
                                                    JsonLine = System.Text.Json.JsonSerializer.Serialize(new
                                                    {
                                                        SemanticRole = msg.SemanticRole,
                                                        CreatedUtc = msg.CreatedUtc,
                                                        Contents = msg.Contents?.Select(c =>
                                                            new { c.Text, c.MediaType, c.AttachmentId })
                                                    }),
                                                    CreatedUtc = DateTime.UtcNow
                                                }).ToList()
                                        };

                                        _logger.LogDebug(
                                            "Built in-memory archive volume {VolumeId} with {LineCount} lines (not persisted locally).",
                                            volume.Id, volume.Lines.Count);

                                        // Hand-off to remote Weaver (System B) which will summarize & call Librarian.Intake.
                                        try
                                        {
                                            var weaverResp = await _weaverApiClient!.PostVolumeAsync(volume, ct)
                                                .ConfigureAwait(false);
                                            if (!weaverResp.IsSuccessStatusCode)
                                            {
                                                _logger.LogWarning(
                                                    "PostVolumeAsync returned non-success {Status} for volume {VolumeId}",
                                                    weaverResp.StatusCode, volume.Id);
                                                var errMsg = new ServerMessage
                                                {
                                                    Id = Guid.NewGuid(),
                                                    SessionId = sessionDataDto.Id,
                                                    SemanticRole = "error",
                                                    Contents = new List<ServerMessageContentPart>
                                                    {
                                                        new(
                                                            $"Failed to hand off archive volume {volume.Id} to Weaver: {weaverResp.StatusCode}")
                                                    },
                                                    GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                                                    CreatedUtc = DateTime.UtcNow,
                                                    ClientMessageId = null
                                                };
                                                sessionDataDto.Messages.Add(errMsg);
                                                await EnqueuePersistMessageAsync(sessionDataDto.Id, errMsg)
                                                    .ConfigureAwait(false);
                                                // do not remove archivedMessages
                                            }
                                            else
                                            {
                                                _logger.LogInformation(
                                                    "PostVolumeAsync succeeded for volume {VolumeId}; clearing archived messages from in-memory session.",
                                                    volume.Id);
                                                // Remove archived messages from in-memory session after successful remote processing
                                                foreach (var msg in archivedMessages)
                                                    sessionDataDto.Messages.Remove(msg);
                                            }
                                        }
                                        catch (Exception exHandOff)
                                        {
                                            _logger.LogError(exHandOff,
                                                "Failed to POST archive volume {VolumeId} to Weaver.", volume.Id);
                                            var errMsg = new ServerMessage
                                            {
                                                Id = Guid.NewGuid(),
                                                SessionId = sessionDataDto.Id,
                                                SemanticRole = "error",
                                                Contents = new List<ServerMessageContentPart>
                                                {
                                                    new(
                                                        $"Failed to hand off archive volume {volume.Id} to Weaver: {exHandOff.Message}")
                                                },
                                                GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                                                CreatedUtc = DateTime.UtcNow,
                                                ClientMessageId = null
                                            };
                                            sessionDataDto.Messages.Add(errMsg);
                                            await EnqueuePersistMessageAsync(sessionDataDto.Id, errMsg)
                                                .ConfigureAwait(false);
                                            // keep archived messages in-memory for retry/diagnosis
                                        }
                                    }

                                    // Remove archived messages from in-memory session after persisting
                                    if (archivedMessages != null)
                                    {
                                        foreach (var msg in archivedMessages)
                                        {
                                            sessionDataDto.Messages.Remove(msg);
                                        }

                                        _logger.LogInformation(
                                            "ContextWeaver callback: Persisted and removed {Count} messages from active session history for session {SessionId}.",
                                            archivedMessages.Count, sessionDataDto.Id);

                                        // Also trigger the session summarizer for short-term memory
                                        if (_librarianClient != null)
                                        {
                                            var (sessionSummary, _) =
                                                await _sessionSummarizer.SummarizeBatchAsync(archivedMessages,
                                                    sessionDataDto.Id.ToString(), ct);
                                            if (!string.IsNullOrWhiteSpace(sessionSummary))
                                            {
                                                _logger.LogInformation(
                                                    "Generated short-term session summary for session {SessionId}, length {Length}. Sending to Librarian.",
                                                    sessionDataDto.Id, sessionSummary.Length);
                                                var intakeRequest =
                                                    new SessionSummaryIntakeRequest(sessionDataDto.Id.ToString(),
                                                        sessionSummary);
                                                await _librarianClient.IntakeSessionSummaryAsync(intakeRequest, ct);
                                            }
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex,
                                        "Failed to persist archived messages for session {SessionId}.",
                                        sessionDataDto.Id);
                                }

                                return;
                            }, targetTokenBudget: 30_000,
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
            var processedContents =
                await _attachmentProcessor.ProcessAsync(clientDto, sessionId, ct).ConfigureAwait(false);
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
                    _logger.LogDebug("Skipping persistence for message {MessageId} with semantic role {Role}",
                        message.Id,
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