using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Adapters.Converters;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Models.Config;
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
    // Note: Move ChatHubAck and ChatStreamItem to separate files in your Models namespace 
    // when organizing imports, but they are retained below or relocated to another file.

    public class ChatRequestHandler
    {
        private readonly ILLMClient _chatClient;
        private readonly ILogger<ChatRequestHandler> _logger;
        private readonly ISessionRepository _sessionRepo;
        private readonly IHubContext<ChatHub> _hub;
        private readonly IAttachmentProcessor _attachmentProcessor;
        private readonly AttachmentsOptions _attachOpts;
        private readonly IBackgroundTaskQueue _bgQueue;
        private readonly ApplicationDbContext _db;
        private readonly ILibrarianClient? _librarianClient;
        private readonly IDiagnosticsService _diagnosticsService;
        private readonly IToolRegistryService _toolRegistryService;
        private readonly FocusChainEngine _focusChainEngine;
        private readonly ICommandRouter _commandRouter;
        private readonly ChatterboxTtsClient? _ttsClient;
        private readonly TtsOptions _ttsOptions;
        private readonly AgenticExecutor _agenticExecutor;
        private readonly string _agenticInstructions;
        private readonly IObserverHandler? _observerHandler;
        private readonly MarkdownPlanManager? _planManager;
        private readonly IOptions<UserTimezoneSettings> _tzSettings;

        public ChatRequestHandler(
            ILLMClient chatClient,
            ILogger<ChatRequestHandler> logger,
            ISessionRepository sessionRepo,
            IHubContext<ChatHub> hub,
            AttachmentsOptions attachOpts,
            IBackgroundTaskQueue bgQueue,
            ApplicationDbContext db,
            IServiceProvider serviceProvider,
            IDiagnosticsService diagnosticsService,
            IAttachmentProcessor attachmentProcessor,
            IToolRegistryService toolRegistryService,
            FocusChainEngine focusChainEngine,
            ICommandRouter commandRouter,
            AgenticExecutor agenticExecutor,
            IConfiguration config,
            IOptions<UserTimezoneSettings> tzSettings,
            ChatterboxTtsClient? ttsClient = null,
            TtsOptions? ttsOptions = null)
        {
            _chatClient = chatClient;
            _logger = logger;
            _sessionRepo = sessionRepo;
            _hub = hub;
            _attachmentProcessor = attachmentProcessor;
            _attachOpts = attachOpts;
            _bgQueue = bgQueue;
            _db = db;
            _librarianClient = serviceProvider.GetService(typeof(ILibrarianClient)) as ILibrarianClient;
            _observerHandler = serviceProvider.GetService(typeof(IObserverHandler)) as IObserverHandler;
            _planManager = serviceProvider.GetService(typeof(MarkdownPlanManager)) as MarkdownPlanManager;
            _diagnosticsService = diagnosticsService;
            _toolRegistryService = toolRegistryService;
            _focusChainEngine = focusChainEngine;
            _commandRouter = commandRouter;
            _agenticExecutor = agenticExecutor;
            _ttsClient = ttsClient;
            _ttsOptions = ttsOptions ?? new TtsOptions();
            _tzSettings = tzSettings;
            var workspaceRoot = config["WorkspaceRoot"] ?? Environment.CurrentDirectory;
            _agenticInstructions = WorkspaceContextLoader.LoadAgenticInstructions(workspaceRoot);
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

            // 1. Resolve Session
            var (sessionDto, clientMessageId) = await RetrieveOrCreateSessionAsync(clientDto, ct).ConfigureAwait(false);
            var sessionDataDto = sessionDto.SessionData;

            // 2. Immediate Ack
            yield return new ChatStreamItem("Ack",
                Ack: new ChatHubAck(sessionDataDto.Id, sessionDataDto.Name, clientMessageId));

            // 3. Command Routing check
            var (commandHandled, commandResultItem) =
                await TryRouteCommandAsync(clientDto, sessionDataDto, ct).ConfigureAwait(false);
            if (commandHandled)
            {
                if (commandResultItem != null) yield return commandResultItem;
                yield break;
            }

            // 4. Process Attachments & Prepare User Message DTO
            var userDto = await PrepareUserMessageAsync(clientDto, sessionDataDto.Id, clientMessageId, ct)
                .ConfigureAwait(false);
            sessionDataDto.Messages.Add(userDto);

            // 5. Broadcast user message to SignalR group & yield user message
            await BroadcastUserMessage(userDto, ct).ConfigureAwait(false);
            yield return new ChatStreamItem("UserMessageAdded", Message: userDto, ClientMessageId: clientMessageId);

            // Enqueue non-blocking persistence
            await EnqueuePersistMessageAsync(sessionDataDto.Id, userDto).ConfigureAwait(false);

            // 6. Handle System Instructions updates
            var effectiveSystemInstruction =
                await ResolveSystemInstructionsAsync(clientDto, sessionDataDto).ConfigureAwait(false);

            // 7. Context aggregation (RAG & Focus Chain)
            var turnContextChunks = await RetrieveRagContextAsync(clientDto, sessionDataDto, ct).ConfigureAwait(false);

            // 8. Load native vision attachments
            var imageBase64Map =
                await PreloadImageAttachmentsAsync(userDto, sessionDataDto.Id, ct).ConfigureAwait(false);

            // 9. Check tool category configurations
            var strategistCategories =
                clientDto.modelSettings?.tools?.enabledCategories ?? ToolProfiles.StrategistDefault;
            var toolDefsHermes = _toolRegistryService.GetToolDefinitionsForHermesPrompt(strategistCategories);
            var hasTools = !string.IsNullOrWhiteSpace(toolDefsHermes);

            // 9.5. Agent role logging
            var agentRole = clientDto.agentRole ?? sessionDataDto.CurrentGhostIdentity ?? "Assistant";
            _logger.LogDebug(
                "ChatRequestHandler: agentRole={AgentRole}, toolCategories={Categories}, hasTools={HasTools}",
                agentRole, string.Join(",", strategistCategories), hasTools);

            _logger.LogDebug(
                "ChatRequestHandler: tool categories={Categories}, hasTools={HasTools}, toolDefsHermes length={HermesLen}",
                string.Join(",", strategistCategories), hasTools, toolDefsHermes?.Length ?? 0);

            // 10. Pre-request archive check — prevents KV cache overflow
            // Skipped for tools path: in-loop selective pruning manages context instead.
            // Pre-loop archival is detrimental for agentic loops (drops early planning/decisions).
            if (!hasTools)
            {
                int extraContextTokens = TokenEstimator.EstimateTextTokens(effectiveSystemInstruction ?? string.Empty);
                extraContextTokens += turnContextChunks.Sum(c => TokenEstimator.EstimateTextTokens(c));
                extraContextTokens += TokenEstimator.EstimateTextTokens(toolDefsHermes ?? string.Empty);

                var preemptiveArchived = await CheckAndTriggerArchiveAsync(sessionDataDto, extraContextTokens, ct)
                    .ConfigureAwait(false);
                if (preemptiveArchived.Count > 0)
                {
                    _logger.LogInformation(
                        "Preemptively archived {Count} messages for session {SessionId} before LLM request.",
                        preemptiveArchived.Count, sessionDataDto.Id);
                    yield return new ChatStreamItem("Status",
                        Token: $"Archived {preemptiveArchived.Count} older messages to free context.",
                        ArchivedMessageIds: preemptiveArchived.ToArray());
                }
            }

            // 11. Build the LLM Request payload
            // When an agent role is active, the stored systemInstructions already contains the composed prompt
            // (role prompt + workspace context + agentic instructions), so skip re-injecting agenticInstructions.
            var hasAgentRole = !string.IsNullOrWhiteSpace(clientDto.agentRole) ||
                               (!string.IsNullOrWhiteSpace(sessionDataDto.CurrentGhostIdentity) &&
                                !string.Equals(sessionDataDto.CurrentGhostIdentity, "Assistant", StringComparison.OrdinalIgnoreCase));
            var llmRequest = LLMRequestBuilder.BuildFromClientDto(
                clientDto with { systemInstructions = effectiveSystemInstruction },
                sessionDataDto.Messages,
                injectedContextChunks: turnContextChunks,
                toolsXml: hasTools ? toolDefsHermes : null,
                agenticInstructions: hasAgentRole ? null : _agenticInstructions,
                imageBase64Map: imageBase64Map,
                tzOptions: _tzSettings
            );

            // Setup tracking for LLM output and TTS
            var assistantMessageId = Guid.NewGuid();
            var sessionIdStr = sessionDataDto.Id.ToString();
            var sentenceSplitter = new StreamingSentenceSplitter();
            int sentenceIndex = 0;
            Task ttsDispatchChain = Task.CompletedTask;

            string fullContent = string.Empty;
            string? finalThinkingContent = null;
            ServerMessage? errMsg = null;
            bool hasError = false;

            // 12. Execute LLM path
            if (hasTools)
            {
                _logger.LogInformation(
                    "ChatRequestHandler: entering streaming agentic path (with tools) for session {SessionId}.",
                    sessionDataDto.Id);

                try
                {
                    await _hub.Clients.Group(sessionIdStr).SendAsync("InitializeStream", sessionIdStr, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exCast)
                {
                    _logger.LogWarning(exCast, "InitializeStream group broadcast failed.");
                }

                var toolMessages = new List<ServerMessage>();
                var channel = Channel.CreateUnbounded<ChatStreamItem>(
                    new UnboundedChannelOptions
                    {
                        SingleReader = true,
                        SingleWriter = false
                    });

                // Accumulate thinking/reasoning content per iteration
                var reasoningSb = new StringBuilder();

                // Build built-in tool handlers for chat path
                var chatBuiltInTools = BuildChatBuiltInTools();

                var executorTask = Task.Run(async () =>
                {
                    try
                    {
                        var agenticResult = await _agenticExecutor.ExecuteWithHistoryAsync(
                            llmRequest,
                            onToken: (token, currentId) =>
                            {
                                channel.Writer.TryWrite(new ChatStreamItem("Token", Token: token));

                                if (_ttsClient != null && _ttsOptions.Enabled)
                                {
                                    var sentences = sentenceSplitter.ProcessToken(token);
                                    foreach (var sentence in sentences)
                                    {
                                        var currentSentence = sentence;
                                        var currentIndex = sentenceIndex++;
                                        ttsDispatchChain = ChainTtsTask(ttsDispatchChain, currentSentence, currentIndex,
                                            sessionIdStr, currentId.ToString(), ct);
                                    }
                                }
                            },
                            onThinkingToken: (token, currentId) =>
                            {
                                channel.Writer.TryWrite(new ChatStreamItem("Thinking", Token: token));
                                reasoningSb.Append(token);
                            },
                            onAssistantResponseReady: async (currentId, displayContent) =>
                            {
                                // Flush remaining TTS buffer specifically for this iteration's assistant message
                                if (_ttsClient != null && _ttsOptions.Enabled)
                                {
                                    var remaining = sentenceSplitter.Flush();
                                    if (!string.IsNullOrWhiteSpace(remaining))
                                    {
                                        var currentIndex = sentenceIndex++;
                                        ttsDispatchChain = ChainTtsTask(ttsDispatchChain, remaining, currentIndex,
                                            sessionIdStr,
                                            currentId.ToString(), ct);
                                    }
                                }

                                // Capture thinking content for this iteration, then reset for next
                                var thinkingText = reasoningSb.ToString().Trim();
                                reasoningSb.Clear();

                                // Create, cache, and immediately persist assistant message for this iteration
                                var assistantDto = CreateAssistantDto(sessionDataDto.Id, displayContent,
                                    sessionDataDto.CurrentGhostIdentity, currentId, thinkingText);
                                sessionDataDto.Messages.Add(assistantDto);
                                await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);

                                // Broadcast to other tabs/sessions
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

                                // Return finalized stream state to client caller
                                channel.Writer.TryWrite(new ChatStreamItem("AssistantMessageAdded",
                                    Message: assistantDto, ClientMessageId: clientMessageId));
                            },
                            onIteration: (iteration, iterationResults) =>
                            {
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
                                        IsForModel = !(clientDto.modelSettings?.disableToolPersistence ?? false),
                                        DoNotSummarize = true,
                                        ClientMessageId = clientMessageId
                                    };

                                    toolMessages.Add(toolMsg);
                                    sessionDataDto.Messages.Add(toolMsg);
                                    _ = _hub.Clients.Group(sessionDataDto.Id.ToString())
                                        .SendAsync("MessageAdded", toolMsg, sessionDataDto.Id.ToString(), null, ct);
                                }
                            },
                            maxIterations: 25,
                            ct: ct,
                            builtInTools: chatBuiltInTools
                        ).ConfigureAwait(false);

                        fullContent = agenticResult.Content;
                        if (agenticResult.HitMaxIterations)
                        {
                            _logger.LogWarning("AgenticExecutor hit max iterations for session {SessionId}.",
                                sessionDataDto.Id);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "AgenticExecutor failed for session {SessionId}.", sessionDataDto.Id);
                        errMsg = CreateErrorServerMessage(sessionDataDto, clientMessageId,
                            $"Agent execution failed: {ex.Message}");
                        hasError = true;
                        throw;
                    }
                    finally
                    {
                        channel.Writer.Complete();
                    }
                }, ct);

                while (await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (channel.Reader.TryRead(out var item))
                    {
                        yield return item;
                    }
                }

                try
                {
                    await executorTask.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Exception already logged and mapped to errMsg in the executor task
                }

                foreach (var toolMsg in toolMessages)
                {
                    await EnqueuePersistMessageAsync(sessionDataDto.Id, toolMsg).ConfigureAwait(false);
                }
            }
            else if (clientDto.modelSettings?.prompt?.stream == true)
            {
                _logger.LogInformation(
                    "ChatRequestHandler: entering streaming path (no tools) for session {SessionId}.",
                    sessionDataDto.Id);

                try
                {
                    await _hub.Clients.Group(sessionIdStr).SendAsync("InitializeStream", sessionIdStr, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exCast)
                {
                    _logger.LogWarning(exCast, "InitializeStream group broadcast failed.");
                }

                // Use StreamWithToolExtractionAsync for thinking separation (even without tools)
                var streamChannel = Channel.CreateUnbounded<ChatStreamItem>(
                    new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

                var streamTask = Task.Run(async () =>
                {
                    try
                    {
                        var streamResponse = await _chatClient.StreamWithToolExtractionAsync(
                            llmRequest,
                            onToken: token =>
                            {
                                streamChannel.Writer.TryWrite(new ChatStreamItem("Token", Token: token));

                                if (_ttsClient != null && _ttsOptions.Enabled)
                                {
                                    var sentences = sentenceSplitter.ProcessToken(token);
                                    foreach (var sentence in sentences)
                                    {
                                        var currentSentence = sentence;
                                        var currentIndex = sentenceIndex++;
                                        ttsDispatchChain = ChainTtsTask(ttsDispatchChain, currentSentence, currentIndex,
                                            sessionIdStr, assistantMessageId.ToString(), ct);
                                    }
                                }
                            },
                            onThinkingToken: token =>
                            {
                                streamChannel.Writer.TryWrite(new ChatStreamItem("Thinking", Token: token));
                            },
                            ct: ct).ConfigureAwait(false);

                        fullContent = streamResponse.DisplayContent ?? string.Empty;
                        finalThinkingContent = streamResponse.ReasoningContent;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Chat client call failed during streaming.");
                        errMsg = CreateErrorServerMessage(sessionDataDto, clientMessageId,
                            "Chat client call failed.");
                        hasError = true;
                    }
                    finally
                    {
                        streamChannel.Writer.Complete();
                    }
                }, ct);

                while (await streamChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (streamChannel.Reader.TryRead(out var streamItem))
                    {
                        yield return streamItem;
                    }
                }

                try
                {
                    await streamTask.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Exception already logged and mapped to errMsg in the stream task
                }
            }
            else
            {
                _logger.LogInformation(
                    "ChatRequestHandler: entering non-streaming path (no tools) for session {SessionId}.",
                    sessionDataDto.Id);
                try
                {
                    var response = await _chatClient.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                    fullContent = response.Content ?? string.Empty;
                    finalThinkingContent = response.ReasoningContent;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Chat client call failed.");
                    errMsg = CreateErrorServerMessage(sessionDataDto, clientMessageId, "Chat client call failed.");
                    hasError = true;
                }
            }

            // 13. Handle any errors during LLM execution
            if (hasError && errMsg != null)
            {
                await EnqueuePersistMessageAsync(sessionDataDto.Id, errMsg).ConfigureAwait(false);
                try
                {
                    await _hub.Clients.Group(sessionIdStr)
                        .SendAsync("MessageAdded", errMsg, sessionIdStr, clientMessageId, ct).ConfigureAwait(false);
                }
                catch (Exception exCast)
                {
                    _logger.LogWarning(exCast, "Group error message broadcast failed.");
                }

                yield return new ChatStreamItem("Error", Message: errMsg);
                yield break;
            }

            // 14. Flush remaining TTS buffers (if not using tools; tools path handles this iteration-by-iteration)
            if (!hasTools && _ttsClient != null && _ttsOptions.Enabled && !string.IsNullOrWhiteSpace(fullContent))
            {
                if (clientDto.modelSettings?.prompt?.stream != true)
                {
                    var sentences = sentenceSplitter.ProcessToken(fullContent);
                    foreach (var sentence in sentences)
                    {
                        var currentSentence = sentence;
                        var currentIndex = sentenceIndex++;
                        ttsDispatchChain = ChainTtsTask(ttsDispatchChain, currentSentence, currentIndex, sessionIdStr,
                            assistantMessageId.ToString(), ct);
                    }
                }

                var remaining = sentenceSplitter.Flush();
                if (!string.IsNullOrWhiteSpace(remaining))
                {
                    var currentIndex = sentenceIndex++;
                    ttsDispatchChain = ChainTtsTask(ttsDispatchChain, remaining, currentIndex, sessionIdStr,
                        assistantMessageId.ToString(), ct);
                }
            }

            // 15. Sync and save final Assistant response (only if not handled by the agentic loop)
            if (!hasTools)
            {
                var assistantDto = CreateAssistantDto(sessionDataDto.Id, fullContent,
                    sessionDataDto.CurrentGhostIdentity,
                    assistantMessageId, finalThinkingContent);
                sessionDataDto.Messages.Add(assistantDto);
                await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);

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

                yield return new ChatStreamItem("AssistantMessageAdded", Message: assistantDto,
                    ClientMessageId: clientMessageId);
            }
        }

        #region Helper Pipelines

        private async Task<(SessionEntityDto Session, string? ClientMessageId)> RetrieveOrCreateSessionAsync(
            ClientRequestDto clientDto, CancellationToken ct)
        {
            Guid? sessionId = null;
            if (!string.IsNullOrWhiteSpace(clientDto.sessionId) &&
                Guid.TryParse(clientDto.sessionId, out var parsedFromBody))
            {
                sessionId = parsedFromBody;
            }

            var clientMessageId =
                string.IsNullOrWhiteSpace(clientDto.clientMessageId) ? null : clientDto.clientMessageId;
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
                    _logger.LogWarning(ex, "Failed to create implicit session collection link for session {SessionId}.",
                        sessionDto.Id);
                }
            }

            return (sessionDto, clientMessageId);
        }

        private async Task<(bool Handled, ChatStreamItem? ResultItem)> TryRouteCommandAsync(
            ClientRequestDto clientDto, SessionInternalDto sessionDataDto, CancellationToken ct)
        {
            var userMessageTextEarly =
                string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());
            var cmdContext = new CommandContext
            {
                SessionId = sessionDataDto.Id.ToString(),
                SessionUuid = sessionDataDto.Id
            };

            var cmdResult = await _commandRouter.TryExecuteAsync(userMessageTextEarly, cmdContext, ct)
                .ConfigureAwait(false);
            if (cmdResult != null)
            {
                var sessionIdStr = sessionDataDto.Id.ToString();

                // /help from chat: trigger modal instead of notification bubble
                if (userMessageTextEarly.Trim().Equals("/help", StringComparison.OrdinalIgnoreCase))
                {
                    await _hub.Clients.Group(sessionIdStr).SendAsync("ShowHelpModal").ConfigureAwait(false);
                    return (true, null);
                }

                var displayText = cmdResult.Success && !string.IsNullOrEmpty(cmdResult.Output)
                    ? cmdResult.Output
                    : (!cmdResult.Success && !string.IsNullOrEmpty(cmdResult.Error)
                        ? cmdResult.Error
                        : "Command executed.");

                var cmdNotification = new ServerMessage
                {
                    Id = Guid.NewGuid(),
                    SemanticRole = "Notification",
                    Contents = new List<ServerMessageContentPart> { new(displayText) },
                    GhostIdentity = null,
                    IsTransient = true,
                    DoNotSummarize = true,
                    IsForModel = false,
                    AttachmentBookmarks = null,
                    CreatedUtc = DateTime.UtcNow
                };

                sessionDataDto.Messages.Add(cmdNotification);
                await _hub.Clients.Group(sessionIdStr).SendAsync("MessageAdded", cmdNotification, sessionIdStr).ConfigureAwait(false);

                return (true, null);
            }

            return (false, null);
        }

        private async Task<ServerMessage> PrepareUserMessageAsync(
            ClientRequestDto clientDto, Guid sessionId, string? clientMessageId, CancellationToken ct)
        {
            var processedContents =
                await _attachmentProcessor.ProcessAsync(clientDto, sessionId, ct).ConfigureAwait(false);
            return CreateUserDto(clientDto, sessionId, clientMessageId, processedContents);
        }

        private async Task<string?> ResolveSystemInstructionsAsync(ClientRequestDto clientDto,
            SessionInternalDto sessionDataDto)
        {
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
                    var updateSucceeded = await _sessionRepo
                        .UpdateSystemInstructionsAsync(sessionDataDto.Id, incomingSystem).ConfigureAwait(false);
                    if (updateSucceeded)
                    {
                        sessionDataDto.SystemInstructions = incomingSystem;
                        effectiveSystemInstruction = incomingSystem;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to update session-level system instructions for session {SessionId}.",
                        sessionDataDto.Id);
                }
            }

            return effectiveSystemInstruction;
        }

        private async Task<List<string>> RetrieveRagContextAsync(
            ClientRequestDto clientDto, SessionInternalDto sessionDataDto, CancellationToken ct)
        {
            var turnContextChunks = new List<string>();
            var userMessageText =
                string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());

            var session = await _db.Sessions.Include(s => s.CollectionLinks)
                .FirstOrDefaultAsync(s => s.Id == sessionDataDto.Id, ct).ConfigureAwait(false);
            var linkedCollectionNames = new List<string>();

            if (session != null)
            {
                linkedCollectionNames.Add($"session_{sessionDataDto.Id.ToString()}");
                foreach (var link in session.CollectionLinks)
                {
                    var collectionName = link.CollectionName;
                    if (!string.IsNullOrWhiteSpace(collectionName) &&
                        !linkedCollectionNames.Contains(collectionName, StringComparer.OrdinalIgnoreCase))
                    {
                        linkedCollectionNames.Add(collectionName);
                    }
                }
            }

            if (_librarianClient != null && linkedCollectionNames.Any())
            {
                try
                {
                    var retrieveResp = await _librarianClient.RetrieveAsync(new RetrieveRequest
                    {
                        Query = userMessageText,
                        TopK = 10,
                        TopKReranked = 3,
                        MinRelevanceScore = clientDto.modelSettings?.minRelevanceScore ?? 0.45,
                        CollectionNames = linkedCollectionNames,
                        Synthesize = true
                    }, ct).ConfigureAwait(false);

                    string? synthesizedContext = null;
                    if (!string.IsNullOrWhiteSpace(retrieveResp?.SynthesizedContext))
                    {
                        synthesizedContext = retrieveResp.SynthesizedContext.Trim();
                        turnContextChunks.Add(synthesizedContext);
                    }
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

            return turnContextChunks;
        }

        private async Task<Dictionary<string, (string MediaType, string Base64)>> PreloadImageAttachmentsAsync(
            ServerMessage userDto, Guid sessionId, CancellationToken ct)
        {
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
                                if (bytes.Length < 12) continue;

                                bool isValidImage = (bytes[0] == 0xFF && bytes[1] == 0xD8) ||
                                                    (bytes[0] == 0x89 && bytes[1] == 0x50) ||
                                                    (bytes[0] == 0x47 && bytes[1] == 0x49) ||
                                                    (bytes[0] == 0x52 && bytes[1] == 0x57) ||
                                                    (bytes[0] == 0x42 && bytes[1] == 0x4D);
                                if (!isValidImage) continue;

                                imageBase64Map[attachment.Id] = (mediaType, Convert.ToBase64String(bytes));
                            }
                            catch (Exception exRead)
                            {
                                _logger.LogWarning(exRead,
                                    "Failed to read or validate image attachment {AttachmentId}.", attachment.Id);
                            }
                        }
                    }
                }
            }
            catch (Exception exPreload)
            {
                _logger.LogWarning(exPreload, "Failed to pre-load image attachments for session {SessionId}",
                    sessionId);
            }

            return imageBase64Map;
        }

        private async Task<List<Guid>> CheckAndTriggerArchiveAsync(
            SessionInternalDto sessionDataDto,
            int extraContextTokens,
            CancellationToken ct)
        {
            const int archiveTokenThreshold = 90_000;
            const int targetRemovalTokens = 30_000;
            var archivedIds = new List<Guid>();
            try
            {
                var estimatedTokens = TokenEstimator.EstimateTokens(sessionDataDto.Messages);
                var totalTokens = estimatedTokens + extraContextTokens;

                if (totalTokens > archiveTokenThreshold)
                {
                    _logger.LogInformation(
                        "Session {SessionId} estimated token count ({MessageTokens} + {ExtraContextTokens} = {TotalTokens}) exceeded threshold ({Threshold}). Archiving oldest messages.",
                        sessionDataDto.Id, estimatedTokens, extraContextTokens, totalTokens, archiveTokenThreshold);

                    var knownArchived = new HashSet<Guid>();
                    if (_librarianClient != null)
                    {
                        try
                        {
                            knownArchived = new HashSet<Guid>(
                                await _librarianClient.GetArchivedMessageIdsAsync(sessionDataDto.Id.ToString(), ct)
                                    .ConfigureAwait(false));
                        }
                        catch (Exception exFetch)
                        {
                            _logger.LogWarning(exFetch, "Failed to fetch archived message IDs for session {SessionId}.",
                                sessionDataDto.Id);
                        }
                    }

                    var toArchive = TokenEstimator.SelectMessagesToRemove(sessionDataDto.Messages, targetRemovalTokens);
                    var newToArchive = toArchive.Where(m => !knownArchived.Contains(m.Id)).ToList();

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

                        var resp = await _librarianClient.IntakeArchiveVolumeAsync(volume, ct).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            archivedIds = newToArchive.Select(m => m.Id).ToList();
                            foreach (var msg in newToArchive) msg.IsArchived = true;
                            sessionDataDto.Messages.RemoveAll(m => archivedIds.Contains(m.Id));

                            await _bgQueue.EnqueueScopedAsync(async (sp, ct2) =>
                            {
                                try
                                {
                                    var repo = sp.GetRequiredService<ISessionRepository>();
                                    var count = await repo.ArchiveMessagesAsync(sessionDataDto.Id, archivedIds)
                                        .ConfigureAwait(false);
                                    _logger.LogInformation("Soft-deleted {Count} messages from session {SessionId}.",
                                        count, sessionDataDto.Id);
                                }
                                catch (Exception exArch)
                                {
                                    _logger.LogError(exArch,
                                        "Failed to soft-delete {Count} messages for session {SessionId}.",
                                        archivedIds.Count, sessionDataDto.Id);
                                }
                            }).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking token count or triggering archive for session {SessionId}.",
                    sessionDataDto.Id);
            }

            return archivedIds;
        }

        private ServerMessage CreateErrorServerMessage(SessionInternalDto sessionDataDto, string? clientMessageId,
            string text)
        {
            return new ServerMessage
            {
                Id = Guid.NewGuid(),
                SessionId = sessionDataDto.Id,
                SemanticRole = "error",
                Contents = new List<ServerMessageContentPart> { new(text) },
                GhostIdentity = sessionDataDto.CurrentGhostIdentity,
                CreatedUtc = DateTime.UtcNow,
                ClientMessageId = clientMessageId
            };
        }

        #endregion

        #region Private Helpers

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

        private ServerMessage CreateUserDto(ClientRequestDto clientDto, Guid sessionId, string? clientMessageId,
            List<ServerMessageContentPart> processedContents)
        {
            return new ServerMessage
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
        }

        private ServerMessage CreateAssistantDto(Guid sessionId, string assistantText, string? ghostIdentity,
            Guid? messageId = null, string? thinkingText = null)
        {
            return new ServerMessage
            {
                Id = messageId ?? Guid.NewGuid(),
                SessionId = sessionId,
                SemanticRole = "Assistant",
                Contents = new List<ServerMessageContentPart> { new(assistantText, thinkingText: thinkingText) },
                GhostIdentity = ghostIdentity,
                CreatedUtc = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc),
                ClientMessageId = null
            };
        }

        private async Task BroadcastUserMessage(ServerMessage user, CancellationToken ct)
        {
            try
            {
                await _hub.Clients.Group(user.SessionId.ToString())
                    .SendAsync("MessageAdded", user, user.SessionId.ToString(), user.ClientMessageId, ct)
                    .ConfigureAwait(false);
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
                        message.Id, role);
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
                var ttsTask = _ttsClient!.GenerateAsync(sentence, ct);
                try
                {
                    await previousChain.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Allow processing to continue even if prior chunks encountered unexpected errors
                }

                if (ct.IsCancellationRequested) return;

                var ttsResult = await ttsTask.ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                var audioBase64 = Convert.ToBase64String(ttsResult.PcmData);

                await _hub.Clients.Group(sessionIdStr)
                    .SendAsync("AudioReady", audioBase64, ttsResult.SampleRate, ttsResult.BitsPerSample, assistantId,
                        index, ct)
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

        private Dictionary<string, Func<string, CancellationToken, Task<string>>>? BuildChatBuiltInTools()
        {
            if (_observerHandler == null || _planManager == null)
                return null;

            return new Dictionary<string, Func<string, CancellationToken, Task<string>>>
            {
                ["explore_codebase"] = async (argsJson, toolCt) =>
                {
                    var query = AgenticExecutor.ExtractExploreQueryFromArgs(argsJson);
                    var exploreResult = await _observerHandler.ExploreCodebaseAsync(query, toolCt).ConfigureAwait(false);
                    _logger.LogInformation("explore_codebase (chat path) returned findings (length {Len})", exploreResult.Findings?.Length ?? 0);
                    return exploreResult.Findings ?? string.Empty;
                },
                ["update_todo"] = async (args, token) =>
                {
                    string markdownContent = "";
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(args);
                        if (doc.RootElement.TryGetProperty("content", out var contentProp))
                        {
                            markdownContent = contentProp.GetString() ?? "";
                        }
                        else if (doc.RootElement.TryGetProperty("markdown", out var mdProp))
                        {
                            markdownContent = mdProp.GetString() ?? "";
                        }
                        else
                        {
                            markdownContent = args.Trim('"');
                        }
                    }
                    catch
                    {
                        markdownContent = args.Trim('"');
                    }

                    if (string.IsNullOrWhiteSpace(markdownContent))
                    {
                        return "Error: markdown content is empty.";
                    }

                    await File.WriteAllTextAsync(_planManager.TodoPath, markdownContent, token).ConfigureAwait(false);

                    var parsed = MarkdownPlanParser.ParsePlan(markdownContent);
                    if (parsed.Count == 0)
                    {
                        return "Error: failed to parse any milestones from markdown. Ensure format matches: ## Milestone N: description, followed by - [ ] steps.";
                    }

                    var lines = markdownContent.Split('\n');
                    var masterObjective = lines.FirstOrDefault(l => l.StartsWith("# ") && !l.StartsWith("## "))?.Replace("# ", "").Trim() ?? "No objective";
                    var targetProject = lines.FirstOrDefault(l => l.StartsWith("Target Project:"))?.Replace("Target Project:", "").Trim() ?? "";

                    var metadata = new ExecutionMetadata
                    {
                        BlueprintId = Guid.NewGuid(),
                        MasterObjective = masterObjective,
                        TargetProject = targetProject,
                        IsGrounded = true
                    };
                    await _planManager.WriteMetadataAsync(metadata, token).ConfigureAwait(false);

                    _logger.LogInformation("update_todo (chat path). {MilestoneCount} milestones, {StepCount} steps. Blueprint {BlueprintId}.",
                        parsed.Count, parsed.Sum(m => m.Steps.Count), metadata.BlueprintId);

                    return $"TODO.md updated successfully. {parsed.Count} milestones, {parsed.Sum(m => m.Steps.Count)} steps. Blueprint ID: {metadata.BlueprintId}";
                }
            };
        }

        #endregion
    }
}