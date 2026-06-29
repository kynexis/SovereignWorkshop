using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Services.AudioProcessing;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Services.Agentic;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services
{
    // Lightweight ack returned to hub caller
    public sealed record ChatHubAck(Guid SessionId, string? SessionName, string? ClientMessageId);

    // Unified streaming envelope structure returned directly over SignalR
    public sealed record ChatStreamItem(
        string Type, // "Ack", "UserMessageAdded", "Token", "Error", "AssistantMessageAdded", "AudioReady"
        string? Token = null,
        ServerMessage? Message = null,
        ChatHubAck? Ack = null,
        string? ClientMessageId = null,
        string? AudioBase64 = null,
        int? AudioSampleRate = null
    );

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
        private readonly IDiagnosticsService _diagnosticsService;
        private readonly IMcpService _mcpService;
        private readonly IToolRegistryService _toolRegistryService;
        private readonly LlmSettings _llmSettings;
        private readonly FocusChainEngine _focusChainEngine;
       private readonly ICommandRouter _commandRouter;
        private readonly ChatterboxTtsClient? _ttsClient;
        private readonly TtsOptions _ttsOptions;
        private readonly AgenticExecutor _agenticExecutor;

        public ChatRequestHandler(
            ILLMClient chatClient,
            ILogger<ChatRequestHandler> logger,
            ISessionRepository sessionRepo, IHubContext<ChatHub> hub,
            IAttachmentStore attachmentStore, AttachmentsOptions attachOpts, IBackgroundTaskQueue bgQueue,
            IServiceScopeFactory scopeFactory, ApplicationDbContext db, IServiceProvider serviceProvider,
            IDiagnosticsService diagnosticsService,
            IAttachmentProcessor attachmentProcessor,
            IMcpService mcpService,
            IToolRegistryService toolRegistryService,
            LlmSettings llmSettings,
            ILibrarianClient? librarianClient,
            IWeaverApiClient? weaverApiClient,
            FocusChainEngine focusChainEngine,
            ICommandRouter commandRouter,
            AgenticExecutor agenticExecutor,
            ChatterboxTtsClient? ttsClient = null,
            TtsOptions? ttsOptions = null)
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
            _diagnosticsService = diagnosticsService;
            _mcpService = mcpService;
            _toolRegistryService = toolRegistryService;
            _llmSettings = llmSettings;
            _focusChainEngine = focusChainEngine;
            _commandRouter = commandRouter;
            _agenticExecutor = agenticExecutor;
            _ttsClient = ttsClient;
            _ttsOptions = ttsOptions ?? new TtsOptions();
        }

        /// <summary>
        /// Orchestrates the process flow via an async enumerable. Yields structural and token
        /// details safely back through the pipeline while honoring cancellation contexts.
        /// </summary>
        public async IAsyncEnumerable<ChatStreamItem> StreamClientRequestAsync(
            ClientRequestDto clientDto,
            [EnumeratorCancellation] CancellationToken ct = default)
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

                // Auto-link the implicit short-term memory collection (session_{id}) to this session.
                try
                {
                    var implicitLink = new Data.Entities.SessionCollectionLink
                    {
                        SessionId = sessionDto.Id,
                        CollectionId = sessionDto.Id,
                        CollectionName = $"session_{sessionDto.Id}",
                        IsWarm = true
                    };
                    _db.SessionCollectionLinks.Add(implicitLink);
                    await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to create implicit session collection link for session {SessionId}.", sessionDto.Id);
                }
            }

            var sessionDataDto = sessionDto.SessionData;

            // Immediately yield an initial acknowledgement back with metadata
            yield return new ChatStreamItem("Ack", Ack: new ChatHubAck(sessionDataDto.Id, sessionDataDto.Name, clientMessageId));

            // Route commands through CommandRouter
            var userMessageTextEarly =
                string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());

            var cmdContext = new SovereignWorkshop.Core.Interfaces.CommandContext
            {
                SessionId = sessionDataDto.Id.ToString(),
                SessionUuid = sessionDataDto.Id
            };

            var cmdResult = await _commandRouter.TryExecuteAsync(userMessageTextEarly, cmdContext, ct).ConfigureAwait(false);
            if (cmdResult != null)
            {
                if (cmdResult.Success && !string.IsNullOrEmpty(cmdResult.Output))
                {
                    yield return new ChatStreamItem("Token", Token: cmdResult.Output);
                }
                else if (!cmdResult.Success && !string.IsNullOrEmpty(cmdResult.Error))
                {
                    yield return new ChatStreamItem("Token", Token: cmdResult.Error);
                }
                yield break;
            }

            // 1) Process attachments into content parts
            var processedContents =
                await ProcessAttachmentsAsync(clientDto, sessionDataDto.Id, ct).ConfigureAwait(false);

            // 2) Create user DTO from client DTO and add to in-memory session
            var userDto = CreateUserDto(clientDto, sessionDataDto.Id, clientMessageId, processedContents);
            sessionDataDto.Messages.Add(userDto);

            // 3) Broadcast to group and yield the finalized user message object back to caller
            await BroadcastUserMessage(userDto, ct).ConfigureAwait(false);
            yield return new ChatStreamItem("UserMessageAdded", Message: userDto, ClientMessageId: clientMessageId);

            // Enqueue non-blocking persistence in background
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

            // RAG: Retrieve context from Collections
            var userMessageText =
                string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());
            string? synthesizedContext = null;
            List<string> turnContextChunks = new List<string>();

            // 1. Gather Linked Collections
            var session = await _db.Sessions.Include(s => s.CollectionLinks)
                .FirstOrDefaultAsync(s => s.Id == sessionDataDto.Id, ct).ConfigureAwait(false);
            var linkedCollectionNames = new List<string>();
            if (session != null)
            {
                linkedCollectionNames.Add($"session_{sessionDataDto.Id}");

                foreach (var link in session.CollectionLinks)
                {
                    var collectionName = link.CollectionName;
                    if (!string.IsNullOrWhiteSpace(collectionName) && !linkedCollectionNames.Contains(collectionName, StringComparer.OrdinalIgnoreCase))
                        linkedCollectionNames.Add(collectionName);
                }
            }

            // 2. Retrieve, Rerank, and Synthesize context from Librarian (System B)
            // Pipeline: ChromaDB (top 10) -> Reranker (top 3) -> 4B Synthesis -> Inject
            if (_librarianClient != null && linkedCollectionNames.Any())
            {
                try
                {
                    var retrieveResp = await _librarianClient.RetrieveAsync(new RetrieveRequest
                    {
                        Query = userMessageText,
                        TopK = 10,               // Retrieve 10 chunks for reranking
                        TopKReranked = 3,        // Keep top 3 after reranking
                        MinRelevanceScore = clientDto.modelSettings?.minRelevanceScore ?? 0.45,
                        CollectionNames = linkedCollectionNames,
                        Synthesize = true         // Enable 4B model synthesis on System B
                    }, ct).ConfigureAwait(false);

                    // Use synthesized context if available (primary injection)
                    if (!string.IsNullOrWhiteSpace(retrieveResp?.SynthesizedContext))
                    {
                        synthesizedContext = retrieveResp.SynthesizedContext.Trim();
                        turnContextChunks.Add(synthesizedContext);
                    }
                    // Fall back to raw reranked chunks if synthesis was not performed
                    else if (retrieveResp?.Contexts?.Any() == true)
                    {
                        turnContextChunks.AddRange(retrieveResp.Contexts.Select(c => c.Trim()));
                    }

                    _diagnosticsService.LogRagOperation(new RagOperationDto
                    {
                        UserQuery = userMessageText,
                        RawChunks = retrieveResp?.Contexts ?? turnContextChunks,
                        ProcessedContext = synthesizedContext ?? "[Turn-Ephemeral Flattened Injection]"
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Librarian retrieval failed for session {SessionId}.", sessionDataDto.Id);
                }
            }
            
            // Pre-load image attachment bytes for native vision processing (current-turn only)
            var imageBase64Map = new Dictionary<string, (string MediaType, string Base64)>();
            try
            {
                var imageAttachmentIds = userDto.Contents
                    .Where(c => !string.IsNullOrWhiteSpace(c.AttachmentId)
                                && c.MediaType != null
                                && c.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    .Select(c => c.AttachmentId!)
                    .Distinct()
                    .ToList();

                if (imageAttachmentIds.Any())
                {
                    var attachments = await _db.Attachments
                        .Where(a => imageAttachmentIds.Contains(a.Id))
                        .AsNoTracking()
                        .ToListAsync(ct)
                        .ConfigureAwait(false);

                    var basePath = _attachOpts.BasePath ?? "Attachments";
                    if (!Path.IsPathRooted(basePath))
                    {
                        basePath = Path.Combine(Directory.GetCurrentDirectory(), basePath);
                    }

                    foreach (var attachment in attachments)
                    {
                        var mediaType = attachment.ContentType ?? "application/octet-stream";
                        var physicalPath = Path.Combine(basePath, attachment.RelativePath);
                        if (File.Exists(physicalPath))
                        {
                            try
                            {
                                var bytes = await File.ReadAllBytesAsync(physicalPath, ct).ConfigureAwait(false);

                                if (bytes.Length < 12)
                                {
                                    _logger.LogWarning("Image attachment {AttachmentId} is too small ({Length} bytes) to be valid. Skipping.", attachment.Id, bytes.Length);
                                    continue;
                                }

                                bool isValidImage = (bytes[0] == 0xFF && bytes[1] == 0xD8) ||
                                                    (bytes[0] == 0x89 && bytes[1] == 0x50) ||
                                                    (bytes[0] == 0x47 && bytes[1] == 0x49) ||
                                                    (bytes[0] == 0x52 && bytes[1] == 0x57) ||
                                                    (bytes[0] == 0x42 && bytes[1] == 0x4D);
                                if (!isValidImage)
                                {
                                    _logger.LogWarning("Image attachment {AttachmentId} has invalid magic bytes for {MediaType}. Skipping.", attachment.Id, mediaType);
                                    continue;
                                }

                                imageBase64Map[attachment.Id] = (mediaType, Convert.ToBase64String(bytes));
                            }
                            catch (Exception exRead)
                            {
                                _logger.LogWarning(exRead, "Failed to read or validate image attachment {AttachmentId}. Skipping.", attachment.Id);
                            }
                        }
                    }
                }
            }
            catch (Exception exPreload)
            {
                _logger.LogWarning(exPreload, "Failed to pre-load image attachments for session {SessionId}", sessionDataDto.Id);
            }
            
            // --- Agentic Loop ---
            // Determine tool categories: client-requested > default workspace
            var strategistCategories = clientDto.modelSettings?.tools?.enabledCategories
                ?? ToolProfiles.StrategistDefault;
            var toolDefsJson = _toolRegistryService.GetToolDefinitionsForLlamaServerByCategories(strategistCategories);
            var hasTools = !string.IsNullOrWhiteSpace(toolDefsJson) && toolDefsJson != "[]";

            _logger.LogInformation(
                "ChatRequestHandler: tool categories={Categories}, hasTools={HasTools}, toolDefsJson length={JsonLen}, preview={Preview}",
                string.Join(",", strategistCategories),
                hasTools,
                toolDefsJson?.Length ?? 0,
                toolDefsJson?.Length > 200 ? toolDefsJson.Substring(0, 200) + "..." : toolDefsJson);

            // Inject focus chain from active blueprint state
            try
            {
                var focusChainXml = await _focusChainEngine.BuildFocusChainXmlAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(focusChainXml))
                {
                    turnContextChunks.Add(focusChainXml.Trim());
                }
            }
            catch (Exception exFc)
            {
                _logger.LogWarning(exFc, "FocusChainEngine failed for session {SessionId}.", sessionDataDto.Id);
            }

            var llmRequest = LLMRequestBuilder.BuildFromClientDto(
                clientDto with { systemInstructions = effectiveSystemInstruction },
                sessionDataDto.Messages,
                injectedContextChunks: turnContextChunks,
                toolsXml: null,
                functionDefinitionsJson: hasTools ? toolDefsJson : null,
                useDeveloperRole: _llmSettings?.UseDeveloperRole ?? false,
                imageBase64Map: imageBase64Map
            ); 

            // Pre-generate the assistant message ID so we can match incoming audio chunks to it
            var assistantMessageId = Guid.NewGuid();
            var sessionIdStr = sessionDataDto.Id.ToString();

            // Prepare stateful TTS sentence pipelines
            var sentenceSplitter = new StreamingSentenceSplitter();
            int sentenceIndex = 0;
            Task ttsDispatchChain = Task.CompletedTask;

            string fullContent = string.Empty;
            ServerMessage? errMsg = null;
            bool hasError = false;

            if (hasTools)
            {
                _logger.LogInformation("ChatRequestHandler: entering agentic tool execution loop for session {SessionId}.", sessionDataDto.Id);

                // --- Agentic tool execution loop ---
                yield return new ChatStreamItem("Status", Token: "Using tools...");

                var allToolResults = new List<ToolCallResult>();
                var toolMessages = new List<ServerMessage>();

                try
                {
                    var agenticResult = await _agenticExecutor.ExecuteWithHistoryAsync(
                        llmRequest,
                        onIteration: (iteration, iterationResults) =>
                        {
                            allToolResults.AddRange(iterationResults);

                            foreach (var tr in iterationResults)
                            {
                                var toolMsg = new ServerMessage
                                {
                                    Id = Guid.NewGuid(),
                                    SessionId = sessionDataDto.Id,
                                    SemanticRole = "Tool",
                                    Contents = new List<ServerMessageContentPart>
                                    {
                                        new($"Tool: {tr.ToolName}\nArguments: {tr.Arguments}\nResult: {tr.Result}")
                                    },
                                    GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                                    CreatedUtc = DateTime.UtcNow,
                                    IsForModel = false,
                                    DoNotSummarize = true,
                                    ClientMessageId = clientMessageId
                                };

                                toolMessages.Add(toolMsg);
                                sessionDataDto.Messages.Add(toolMsg);
                                _ = _hub.Clients.Group(sessionIdStr)
                                    .SendAsync("MessageAdded", toolMsg, sessionIdStr, null, ct);
                            }
                        },
                        maxIterations: 5,
                        ct: ct
                    ).ConfigureAwait(false);

                    fullContent = agenticResult.Content;

                    if (agenticResult.HitMaxIterations)
                    {
                        _logger.LogWarning("AgenticExecutor hit max iterations for session {SessionId}.", sessionDataDto.Id);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "AgenticExecutor failed for session {SessionId}.", sessionDataDto.Id);
                    errMsg = new ServerMessage
                    {
                        Id = Guid.NewGuid(),
                        SessionId = sessionDataDto.Id,
                        SemanticRole = "error",
                        Contents = new List<ServerMessageContentPart> { new($"Agent execution failed: {ex.Message}") },
                        GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                        CreatedUtc = DateTime.UtcNow,
                        ClientMessageId = clientMessageId
                    };
                    hasError = true;
                }

                // Persist tool messages
                foreach (var toolMsg in toolMessages)
                {
                    await EnqueuePersistMessageAsync(sessionDataDto.Id, toolMsg).ConfigureAwait(false);
                }

                // Yield tool messages to caller stream
                foreach (var toolMsg in toolMessages)
                {
                    yield return new ChatStreamItem("ToolMessage", Message: toolMsg);
                }

                // Stream final content as word chunks
                if (!string.IsNullOrWhiteSpace(fullContent))
                {
                    var words = fullContent.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var word in words)
                    {
                        yield return new ChatStreamItem("Token", Token: word + " ");
                    }
                }
            }
            else if (clientDto.modelSettings?.prompt?.stream == true)
            {
                _logger.LogInformation("ChatRequestHandler: entering streaming path (no tools) for session {SessionId}.", sessionDataDto.Id);

                var tokenBuilder = new StringBuilder();

                // Optional broadcast to group for passive listeners
                try
                {
                    await _hub.Clients.Group(sessionDataDto.Id.ToString())
                        .SendAsync("InitializeStream", sessionDataDto.Id.ToString(), ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exCast)
                {
                    _logger.LogWarning(exCast, "InitializeStream group broadcast failed.");
                }

                // Resolve enumerator and perform clean try-finally iteration to prevent syntax issues
                var enumerator = _chatClient.StreamChatAsync(llmRequest, ct).GetAsyncEnumerator(ct);
                try
                {
                    while (true)
                    {
                        string? token = null;
                        bool moveNextSucceeded = false;

                        // Tight, isolated try-catch containing NO yields to protect the pipeline
                        try
                        {
                            moveNextSucceeded = await enumerator.MoveNextAsync().ConfigureAwait(false);
                            if (moveNextSucceeded)
                            {
                                token = enumerator.Current;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Chat client call failed during streaming.");
                            errMsg = new ServerMessage
                            {
                                Id = Guid.NewGuid(),
                                SessionId = sessionDataDto.Id,
                                SemanticRole = "error",
                                Contents = new List<ServerMessageContentPart> { new("Chat client call failed.") },
                                GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                                CreatedUtc = DateTime.UtcNow,
                                ClientMessageId = clientMessageId
                            };
                            hasError = true;
                            break;
                        }

                        if (!moveNextSucceeded)
                        {
                            break; // Iteration naturally completed
                        }

                        if (token != null)
                        {
                            tokenBuilder.Append(token);

                            // --- TTS STREAMING INTERCEPTION ---
                            if (_ttsClient != null && _ttsOptions.Enabled)
                            {
                                var sentences = sentenceSplitter.ProcessToken(token);
                                foreach (var sentence in sentences)
                                {
                                    var currentSentence = sentence;
                                    var currentIndex = sentenceIndex++;

                                    // Chain tasks to maintain strict delivery order, while allowing parallel generation
                                    ttsDispatchChain = ChainTtsTask(
                                        ttsDispatchChain,
                                        currentSentence,
                                        currentIndex,
                                        sessionIdStr,
                                        assistantMessageId.ToString(),
                                        ct
                                    );
                                }
                            }

                            // Yield directly back to Caller connection stream (Safe: outside any catch block)
                            yield return new ChatStreamItem("Token", Token: token);

                        }
                    }
                }
                finally
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }

                fullContent = tokenBuilder.ToString();
            }
            else
            {
                _logger.LogInformation("ChatRequestHandler: entering non-streaming path (no tools) for session {SessionId}.", sessionDataDto.Id);

                // Tight, isolated try-catch block containing NO yields
                try
                {
                    var response = await _chatClient.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                    fullContent = response.Content ?? string.Empty;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Chat client call failed.");
                    errMsg = new ServerMessage
                    {
                        Id = Guid.NewGuid(),
                        SessionId = sessionDataDto.Id,
                        SemanticRole = "error",
                        Contents = new List<ServerMessageContentPart> { new("Chat client call failed.") },
                        GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                        CreatedUtc = DateTime.UtcNow,
                        ClientMessageId = clientMessageId
                    };
                    hasError = true;
                }
            }

            // Yield error safely outside of any try-catch context
            if (hasError && errMsg != null)
            {
                await EnqueuePersistMessageAsync(sessionDataDto.Id, errMsg).ConfigureAwait(false);
                
                try
                {
                    await _hub.Clients.Group(sessionDataDto.Id.ToString())
                        .SendAsync("MessageAdded", errMsg, sessionDataDto.Id.ToString(), clientMessageId, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exCast)
                {
                    _logger.LogWarning(exCast, "Group error message broadcast failed.");
                }

                yield return new ChatStreamItem("Error", Message: errMsg);
                yield break; // Exit execution early on error
            }

            // Ensure we process any remaining text still stuck in the sentence buffer
            if (_ttsClient != null && _ttsOptions.Enabled && !string.IsNullOrWhiteSpace(fullContent))
            {
                // For non-streaming fallback, process sentences here
                if (clientDto.modelSettings?.prompt?.stream != true)
                {
                    var sentences = sentenceSplitter.ProcessToken(fullContent);
                    foreach (var sentence in sentences)
                    {
                        var currentSentence = sentence;
                        var currentIndex = sentenceIndex++;
                        ttsDispatchChain = ChainTtsTask(ttsDispatchChain, currentSentence, currentIndex, sessionIdStr, assistantMessageId.ToString(), ct);
                    }
                }

                var remaining = sentenceSplitter.Flush();
                if (!string.IsNullOrWhiteSpace(remaining))
                {
                    var currentIndex = sentenceIndex++;
                    ttsDispatchChain = ChainTtsTask(
                        ttsDispatchChain,
                        remaining,
                        currentIndex,
                        sessionIdStr,
                        assistantMessageId.ToString(),
                        ct
                    );
                }
            }

            // Create completed assistant message using the pre-generated assistantMessageId
            var assistantDto = CreateAssistantDto(sessionDataDto.Id, fullContent, sessionDataDto.CurrentGhostIdentity, assistantMessageId);

            // Save and enqueue persistence asynchronously
            sessionDataDto.Messages.Add(assistantDto);
            await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);

            // Broadcast final synced state to passive listeners in the group
            try
            {
                await _hub.Clients.Group(sessionIdStr)
                    .SendAsync("MessageAdded", assistantDto, sessionIdStr, clientMessageId, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exCast)
            {
                _logger.LogWarning(exCast, "Assistant message group broadcast failed.");
            }

            yield return new ChatStreamItem("AssistantMessageAdded", Message: assistantDto, ClientMessageId: clientMessageId);

            // --- Archive Trigger (non-blocking) ---
            const int archiveTokenThreshold = 64_000;
            const int targetRemovalTokens = 32_000;
            try
            {
                var estimatedTokens = TokenEstimator.EstimateTokens(sessionDataDto.Messages);
                if (estimatedTokens * 1.1 > archiveTokenThreshold)
                {
                    _logger.LogInformation(
                        "Session {SessionId} estimated token count ({TokenCount}) exceeded threshold ({Threshold}). Archiving oldest messages.",
                        sessionDataDto.Id, estimatedTokens, archiveTokenThreshold);

                    // Fetch already-archived message IDs for idempotency
                    var archivedIds = new HashSet<Guid>();
                    if (_librarianClient != null)
                    {
                        try
                        {
                            archivedIds = new HashSet<Guid>(
                                await _librarianClient.GetArchivedMessageIdsAsync(sessionDataDto.Id.ToString(), ct).ConfigureAwait(false));
                        }
                        catch (Exception exFetch)
                        {
                            _logger.LogWarning(exFetch, "Failed to fetch archived message IDs for session {SessionId}.", sessionDataDto.Id);
                        }
                    }

                    var toArchive = TokenEstimator.SelectMessagesToRemove(sessionDataDto.Messages, targetRemovalTokens);

                    // Exclude messages already archived
                    var newToArchive = toArchive.Where(m => !archivedIds.Contains(m.Id)).ToList();

                    if (newToArchive.Count > 0 && _librarianClient != null)
                    {
                        var volume = new ArchiveVolumeDto
                        {
                            Id = Guid.NewGuid(),
                            ConversationId = sessionDataDto.Id.ToString(),
                            CreatedUtc = DateTime.UtcNow,
                            Lines = newToArchive.Select((msg, idx) => new ArchiveLineDto
                            {
                                Id = Guid.NewGuid(),
                                VolumeId = Guid.Empty,
                                Sequence = idx + 1,
                                ServerMessageId = msg.Id,
                                JsonLine = System.Text.Json.JsonSerializer.Serialize(new
                                {
                                    SemanticRole = msg.SemanticRole,
                                    CreatedUtc = msg.CreatedUtc,
                                    Contents = msg.Contents?.Select(c => new { c.Text, c.MediaType, c.AttachmentId })
                                }),
                                CreatedUtc = DateTime.UtcNow
                            }).ToList()
                        };

                        try
                        {
                            var resp = await _librarianClient.IntakeArchiveVolumeAsync(volume, ct).ConfigureAwait(false);
                            if (resp.IsSuccessStatusCode)
                            {
                                // Soft-delete: mark in-memory and enqueue DB update
                                var archivedMsgIds = newToArchive.Select(m => m.Id).ToList();
                                foreach (var msg in newToArchive)
                                    msg.IsArchived = true;

                                // Enqueue background soft-delete in Server DB
                                await _bgQueue.EnqueueScopedAsync(async (sp, ct2) =>
                                {
                                    try
                                    {
                                        var repo = sp.GetRequiredService<ISessionRepository>();
                                        var count = await repo.ArchiveMessagesAsync(sessionDataDto.Id, archivedMsgIds).ConfigureAwait(false);
                                        _logger.LogInformation(
                                            "Soft-deleted {Count} messages from session {SessionId}.",
                                            count, sessionDataDto.Id);
                                    }
                                    catch (Exception exArch)
                                    {
                                        _logger.LogError(exArch, "Failed to soft-delete {Count} messages for session {SessionId}.",
                                            archivedMsgIds.Count, sessionDataDto.Id);
                                    }
                                }).ConfigureAwait(false);

                                _logger.LogInformation(
                                    "Archived {Count} messages from session {SessionId} (volume {VolumeId}). Remaining ~{RemainingTokens} tokens.",
                                    newToArchive.Count, sessionDataDto.Id, volume.Id,
                                    TokenEstimator.EstimateTokens(sessionDataDto.Messages.Where(m => !m.IsArchived).ToList()));
                            }
                            else
                            {
                                _logger.LogWarning(
                                    "IntakeArchiveVolumeAsync returned {Status} for volume {VolumeId}",
                                    resp.StatusCode, volume.Id);
                            }
                        }
                        catch (Exception exHandOff)
                        {
                            _logger.LogError(exHandOff, "Failed to POST archive volume {VolumeId} to Librarian.", volume.Id);
                        }
                    }
                    else if (newToArchive.Count == 0 && archivedIds.Count > 0)
                    {
                        _logger.LogInformation(
                            "All messages for session {SessionId} are already archived ({ArchivedCount} known). Skipping.",
                            sessionDataDto.Id, archivedIds.Count);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking token count or triggering archive for session {SessionId}.", sessionDataDto.Id);
            }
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

        private ServerMessage CreateAssistantDto(Guid sessionId, string assistantText, string? ghostIdentity, Guid? messageId = null)
        {
            return new ServerMessage
            {
                Id = messageId ?? Guid.NewGuid(),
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
                await _hub.Clients.Group(user.SessionId.ToString()).SendAsync("MessageAdded", user, user.SessionId.ToString(), user.ClientMessageId,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Broadcasting user message via SignalR failed.");
            }
        }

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
                    await repo.AppendMessageAsync(sessionId, message).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enqueue background persistence for message {MessageId}.", message?.Id);
            }
        }

        /// <summary>
        /// Starts TTS processing concurrently in the background, but blocks delivery until the preceding
        /// audio chunks are completed. This achieves seamless parallel preprocessing with in-order playback.
        /// </summary>
        private async Task ChainTtsTask(
            Task previousChain,
            string sentence,
            int index,
            string sessionIdStr,
            string assistantId,
            CancellationToken ct)
        {
            try
            {
                // 1. Immediately initiate TTS generation in the background (concurrent generation)
                var ttsTask = _ttsClient!.GenerateAsync(sentence, ct);

                // 2. Wait for the prior link in the dispatch chain to complete
                try
                {
                    await previousChain.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Allow processing to continue even if prior chunks encountered unexpected errors
                }

                if (ct.IsCancellationRequested) return;

                // 3. Wait for our own generation to finish
                var ttsResult = await ttsTask.ConfigureAwait(false);

                if (ct.IsCancellationRequested) return;

                var audioBase64 = Convert.ToBase64String(ttsResult.PcmData);

                // 4. Send sequentially aligned data to the clients
                await _hub.Clients.Group(sessionIdStr)
                    .SendAsync("AudioReady", audioBase64, ttsResult.SampleRate, ttsResult.BitsPerSample, assistantId, index, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("TTS chunk generation cancelled for index {Index}.", index);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "TTS chunk generation/dispatch failed for index {Index}.", index);
            }
        }

    }
}