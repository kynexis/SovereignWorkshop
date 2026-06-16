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
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services
{
    // Lightweight ack returned to hub caller
    public sealed record ChatHubAck(Guid SessionId, string? SessionName, string? ClientMessageId);

    // Unified streaming envelope structure returned directly over SignalR
    public sealed record ChatStreamItem(
        string Type, // "Ack", "UserMessageAdded", "Token", "Error", "AssistantMessageAdded"
        string? Token = null,
        ServerMessage? Message = null,
        ChatHubAck? Ack = null,
        string? ClientMessageId = null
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
        private readonly CommitPlanHandler _commitPlanHandler;
        private readonly IObserverHandler _observerHandler;
        private readonly IArtificerHandler _artificerHandler;
        private readonly IExecutionArchiver _executionArchiver;
        private readonly ISlotStateManager _slotStateManager;
        private readonly IQuestionService _questionService;

        private static readonly Regex ToolCallRegex =
            new(@"<tool_code>(.*?)</tool_code>", RegexOptions.Singleline | RegexOptions.Compiled);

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
            CommitPlanHandler commitPlanHandler,
            IObserverHandler observerHandler,
            IArtificerHandler artificerHandler,
            IExecutionArchiver executionArchiver,
            ISlotStateManager slotStateManager,
            IQuestionService questionService)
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
            _commitPlanHandler = commitPlanHandler;
            _observerHandler = observerHandler;
            _artificerHandler = artificerHandler;
            _executionArchiver = executionArchiver;
            _slotStateManager = slotStateManager;
            _questionService = questionService;
        }
        
        //TODO: Mark commands (e.g. /command) as IsForModel = False
        //TODO: When /commit-plan is run and the Observer takes over Slot 0 from the Strategist, create a new session and update the client's session ID + UI.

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

            // Handle commands
            var userMessageTextEarly =
                string.Join(" ", clientDto.contents?.Select(c => c.Text) ?? Enumerable.Empty<string>());

            // Handle /draft-plan command
            if (userMessageTextEarly.TrimStart().StartsWith("/draft-plan", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Generating draft plan from Strategist session...");

                var recentMessages = sessionDataDto.Messages
                    .Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(m => m.CreatedUtc)
                    .Take(10)
                    .ToList();

                var draftResult = await _commitPlanHandler.DraftPlanAsync(recentMessages, ct).ConfigureAwait(false);

                if (!draftResult.success)
                {
                    yield return new ChatStreamItem("Token", Token: $"Draft plan failed: {draftResult.error}");
                    yield break;
                }

                yield return new ChatStreamItem("Token", Token: $"Draft plan saved to active_plan_draft.md. Review and edit as needed.");
                yield break;
            }

            // Handle /commit-plan command
            if (userMessageTextEarly.TrimStart().StartsWith("/commit-plan", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Reading draft plan...");

                var draftPath = Path.Combine(Directory.GetCurrentDirectory(), "active_plan_draft.md");
                if (!File.Exists(draftPath))
                {
                    yield return new ChatStreamItem("Token", Token: "No draft plan found. Run /draft-plan first.");
                    yield break;
                }

                var draftMarkdown = await File.ReadAllTextAsync(draftPath, ct).ConfigureAwait(false);
                yield return new ChatStreamItem("Token", Token: "Saving Strategist state and handing off to Observer...");

                // Save Strategist KV cache state, then erase Slot 0 for Observer handoff
                string? strategistSaveError = null;
                try
                {
                    await _slotStateManager.SaveSlotStateAsync(0, $"strategist_pre_commit_{DateTime.UtcNow:yyyyMMddHHmmss}.bin", ct).ConfigureAwait(false);
                    await _slotStateManager.ResetSlotAsync(0, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to save Strategist slot state for commit-plan");
                    strategistSaveError = ex.Message;
                }

                if (!string.IsNullOrEmpty(strategistSaveError))
                {
                    yield return new ChatStreamItem("Token", Token: $"Warning: Failed to save Strategist state: {strategistSaveError}. Proceeding without state preservation.");
                }

                yield return new ChatStreamItem("Token", Token: "Observer is grounding the plan against the codebase...");

                // Fire async finalization in background
                var targetSessionId = sessionDataDto.Id.ToString();
                _logger.LogInformation("ChatRequestHandler: starting commit-plan finalization for session {SessionId}", targetSessionId);

                // Build built-in tools dict for Observer
                var builtInTools = new Dictionary<string, Func<string, CancellationToken, Task<string>>>
                {
                    ["ask_question"] = async (argsJson, _) =>
                    {
                        var question = SovereignWorkshop.Server.Services.AgenticExecutor.ExtractQuestionFromArgs(argsJson);
                        _logger.LogInformation("ChatRequestHandler: broadcasting ObserverQuestion to session {SessionId}: {Question}", targetSessionId, question);
                        await _hub.Clients.Group(targetSessionId).SendAsync("ObserverQuestion", new
                        {
                            question
                        }).ConfigureAwait(false);

                        _logger.LogInformation("ChatRequestHandler: waiting for user answer for session {SessionId}", targetSessionId);
                        var answer = await _questionService.AskQuestionAsync(targetSessionId, question, ct).ConfigureAwait(false);
                        _logger.LogInformation("ChatRequestHandler: received answer for session {SessionId}: {Answer}", targetSessionId, answer);
                        return System.Text.Json.JsonSerializer.Serialize(new { answer });
                    },
                    ["explore_codebase"] = async (argsJson, toolCt) =>
                    {
                        var query = SovereignWorkshop.Server.Services.AgenticExecutor.ExtractExploreQueryFromArgs(argsJson);
                        var exploreResult = await _observerHandler.ExploreCodebaseAsync(query, toolCt).ConfigureAwait(false);
                        _logger.LogInformation("ChatRequestHandler: explore_codebase returned findings (length {Len})", exploreResult.Findings?.Length ?? 0);
                        return exploreResult.Findings;
                    }
                };

                _ = Task.Run(async () =>
                {
                    try
                    {
                        _logger.LogInformation("ChatRequestHandler: FinalizePlanAsync started for session {SessionId}", targetSessionId);
                        var finalizeResult = await _observerHandler.FinalizePlanAsync(
                            draftMarkdown,
                            builtInTools,
                            ct).ConfigureAwait(false);

                        if (finalizeResult.Success)
                        {
                            var bp = finalizeResult.Blueprint!;
                            _logger.LogInformation("ChatRequestHandler: commit-plan succeeded for session {SessionId}. Blueprint {BlueprintId}, {MilestoneCount} milestones, {StepCount} steps.",
                                targetSessionId, bp.BlueprintId, bp.Milestones.Count, bp.Milestones.Sum(m => m.Steps.Count));
                            await _hub.Clients.Group(targetSessionId).SendAsync("CommitPlanComplete", new
                            {
                                blueprintId = bp.BlueprintId,
                                masterObjective = bp.MasterObjective,
                                isGrounded = bp.IsGrounded,
                                milestoneCount = bp.Milestones.Count,
                                stepCount = bp.Milestones.Sum(m => m.Steps.Count)
                            }).ConfigureAwait(false);
                        }
                        else
                        {
                            _logger.LogWarning("ChatRequestHandler: commit-plan failed for session {SessionId}: {Error}", targetSessionId, finalizeResult.Error);
                            await _hub.Clients.Group(targetSessionId).SendAsync("CommitPlanError", new
                            {
                                error = finalizeResult.Error
                            }).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "ChatRequestHandler: commit-plan finalization exception for session {SessionId}", targetSessionId);
                        await _hub.Clients.Group(targetSessionId).SendAsync("CommitPlanError", new
                        {
                            error = ex.Message
                        }).ConfigureAwait(false);
                    }
                }, ct);

                yield return new ChatStreamItem("Token", Token: "Plan finalization started. Observer will ground the plan and may ask questions. Progress will be streamed.");
                yield break;
            }

            // Handle /execute-plan command
            if (userMessageTextEarly.TrimStart().StartsWith("/execute-plan", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Loading active blueprint...");

                string? executeError = null;
                ActiveBlueprintState? execBlueprint = null;

                var execStatePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
                if (File.Exists(execStatePath))
                {
                    try
                    {
                        var json = await File.ReadAllTextAsync(execStatePath, ct).ConfigureAwait(false);
                        execBlueprint = System.Text.Json.JsonSerializer.Deserialize<ActiveBlueprintState>(json);
                    }
                    catch (Exception ex)
                    {
                        executeError = $"Failed to load blueprint: {ex.Message}";
                    }
                }
                else
                {
                    executeError = "No active blueprint found. Use /commit-plan first.";
                }

                if (!string.IsNullOrEmpty(executeError))
                {
                    yield return new ChatStreamItem("Token", Token: executeError);
                    yield break;
                }

                if (execBlueprint == null)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint is empty.");
                    yield break;
                }

                if (!execBlueprint.IsGrounded)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint is not grounded. Wait for pre-flight grounding to complete.");
                    yield break;
                }

                if (execBlueprint.RequiresHumanIntervention)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint requires human intervention. Resolve blockers before executing.");
                    yield break;
                }

                var execSummary = $"Executing blueprint: \"{execBlueprint.MasterObjective}\" — {execBlueprint.Milestones.Count} milestone(s), {execBlueprint.Milestones.Sum(m => m.Steps.Count)} step(s).";
                yield return new ChatStreamItem("Token", Token: execSummary);

                // Fire async execution in background
                var execSessionId = sessionDataDto.Id.ToString();
                var execBlueprintId = execBlueprint.BlueprintId;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var execResult = await _artificerHandler.ExecuteFullBlueprintAsync(execBlueprintId, execSessionId, ct).ConfigureAwait(false);

                        if (execResult.Success)
                        {
                            await _hub.Clients.Group(execSessionId).SendAsync("ExecutionComplete", new
                            {
                                blueprintId = execBlueprintId,
                                completedMilestones = execResult.CompletedMilestones,
                                totalMilestones = execResult.TotalMilestones
                            }).ConfigureAwait(false);
                        }
                        else
                        {
                            await _hub.Clients.Group(execSessionId).SendAsync("ExecutionFailed", new
                            {
                                blueprintId = execBlueprintId,
                                error = execResult.Error,
                                completedMilestones = execResult.CompletedMilestones,
                                totalMilestones = execResult.TotalMilestones
                            }).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Blueprint execution failed for {BlueprintId}", execBlueprintId);
                        await _hub.Clients.Group(execSessionId).SendAsync("ExecutionError", new
                        {
                            blueprintId = execBlueprintId,
                            error = ex.Message
                        }).ConfigureAwait(false);
                    }
                }, ct);

                yield break;
            }

            // Handle /undo command
            if (userMessageTextEarly.TrimStart().StartsWith("/undo", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Rolling back current milestone...");

                string? undoError = null;
                ActiveBlueprintState? undoBlueprint = null;

                var undoStatePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
                if (File.Exists(undoStatePath))
                {
                    try
                    {
                        var json = await File.ReadAllTextAsync(undoStatePath, ct).ConfigureAwait(false);
                        undoBlueprint = System.Text.Json.JsonSerializer.Deserialize<ActiveBlueprintState>(json);
                    }
                    catch (Exception ex)
                    {
                        undoError = $"Failed to load blueprint: {ex.Message}";
                    }
                }
                else
                {
                    undoError = "No active blueprint found.";
                }

                if (!string.IsNullOrEmpty(undoError))
                {
                    yield return new ChatStreamItem("Token", Token: undoError);
                    yield break;
                }

                if (undoBlueprint == null)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint is empty.");
                    yield break;
                }

                var undoSessionId = sessionDataDto.Id.ToString();
                await _artificerHandler.RollbackMilestoneAsync(undoBlueprint.BlueprintId, undoSessionId, ct).ConfigureAwait(false);

                yield return new ChatStreamItem("Token", Token: "Milestone rolled back successfully.");
                yield break;
            }

            // Handle /archive-execution command
            if (userMessageTextEarly.TrimStart().StartsWith("/archive-execution", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Archiving execution results...");

                string? archiveError = null;
                ActiveBlueprintState? archiveBlueprint = null;

                var archiveStatePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
                if (File.Exists(archiveStatePath))
                {
                    try
                    {
                        var json = await File.ReadAllTextAsync(archiveStatePath, ct).ConfigureAwait(false);
                        archiveBlueprint = System.Text.Json.JsonSerializer.Deserialize<ActiveBlueprintState>(json);
                    }
                    catch (Exception ex)
                    {
                        archiveError = $"Failed to load blueprint: {ex.Message}";
                    }
                }
                else
                {
                    archiveError = "No active blueprint found. Use /commit-plan first.";
                }

                if (!string.IsNullOrEmpty(archiveError))
                {
                    yield return new ChatStreamItem("Token", Token: archiveError);
                    yield break;
                }

                if (archiveBlueprint == null)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint is empty.");
                    yield break;
                }

                var archiveSessionId = sessionDataDto.Id.ToString();
                var archiveBlueprintId = archiveBlueprint.BlueprintId;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _hub.Clients.Group(archiveSessionId).SendAsync("ArchivingStarted", new
                        {
                            blueprintId = archiveBlueprintId,
                            bookTitle = archiveBlueprint.MasterObjective
                        }).ConfigureAwait(false);

                        var archivalResult = await _executionArchiver.ArchiveExecutionAsync(archiveBlueprint, ct).ConfigureAwait(false);

                        await _hub.Clients.Group(archiveSessionId).SendAsync(
                            archivalResult.Success ? "ArchivingComplete" : "ArchivingFailed", new
                            {
                                blueprintId = archiveBlueprintId,
                                success = archivalResult.Success,
                                bookTitle = archivalResult.BookTitle,
                                sectionsArchived = archivalResult.SectionsArchived,
                                error = archivalResult.Error
                            }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Archive execution failed for {BlueprintId}", archiveBlueprintId);
                        await _hub.Clients.Group(archiveSessionId).SendAsync("ArchivingFailed", new
                        {
                            blueprintId = archiveBlueprintId,
                            error = ex.Message
                        }).ConfigureAwait(false);
                    }
                }, ct);

                yield return new ChatStreamItem("Token", Token: "Archiving started in background. Check SignalR events for progress.");
                yield break;
            }

            // Handle /resume-execution command
            if (userMessageTextEarly.TrimStart().StartsWith("/resume-execution", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Checking blueprint state...");

                string? resumeError = null;
                ActiveBlueprintState? resumeBlueprint = null;

                var resumeStatePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
                if (File.Exists(resumeStatePath))
                {
                    try
                    {
                        var json = await File.ReadAllTextAsync(resumeStatePath, ct).ConfigureAwait(false);
                        resumeBlueprint = System.Text.Json.JsonSerializer.Deserialize<ActiveBlueprintState>(json);
                    }
                    catch (Exception ex)
                    {
                        resumeError = $"Failed to load blueprint: {ex.Message}";
                    }
                }
                else
                {
                    resumeError = "No active blueprint found.";
                }

                if (!string.IsNullOrEmpty(resumeError))
                {
                    yield return new ChatStreamItem("Token", Token: resumeError);
                    yield break;
                }

                if (resumeBlueprint == null)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint is empty.");
                    yield break;
                }

                if (!resumeBlueprint.RequiresHumanIntervention)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint does not require human intervention. Use /execute-plan to run.");
                    yield break;
                }

                // Clear intervention flag and reset safety counters
                resumeBlueprint.RequiresHumanIntervention = false;
                resumeBlueprint.EditEntropyCounter = 0;
                resumeBlueprint.SameErrorRecursionCount = 0;
                resumeBlueprint.LastCompilerErrorMessage = null;

                // Clear blockers
                resumeBlueprint.IdentifiedBlockers.Clear();

                var resumeJson = System.Text.Json.JsonSerializer.Serialize(resumeBlueprint,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(resumeStatePath, resumeJson, ct).ConfigureAwait(false);

                yield return new ChatStreamItem("Token", Token: "Intervention cleared. Safety counters reset. Use /execute-plan to resume.");
                yield break;
            }

            // Handle /restore-strategist command
            if (userMessageTextEarly.TrimStart().StartsWith("/restore-strategist", StringComparison.OrdinalIgnoreCase))
            {
                yield return new ChatStreamItem("Token", Token: "Restoring Strategist session...");

                string? restoreError = null;
                ActiveBlueprintState? restoreBlueprint = null;

                var restoreStatePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
                if (File.Exists(restoreStatePath))
                {
                    try
                    {
                        var json = await File.ReadAllTextAsync(restoreStatePath, ct).ConfigureAwait(false);
                        restoreBlueprint = System.Text.Json.JsonSerializer.Deserialize<ActiveBlueprintState>(json);
                    }
                    catch (Exception ex)
                    {
                        restoreError = $"Failed to load blueprint: {ex.Message}";
                    }
                }
                else
                {
                    restoreError = "No active blueprint found. Cannot restore Strategist state.";
                }

                if (!string.IsNullOrEmpty(restoreError))
                {
                    yield return new ChatStreamItem("Token", Token: restoreError);
                    yield break;
                }

                if (restoreBlueprint == null)
                {
                    yield return new ChatStreamItem("Token", Token: "Blueprint is empty.");
                    yield break;
                }

                var strategistSnapshot = $"strategist_{restoreBlueprint.BlueprintId}.bin";
                string? restoreSlotError = null;
                try
                {
                    await _slotStateManager.LoadSlotStateAsync(0, strategistSnapshot, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to restore Strategist slot state for blueprint {BlueprintId}", restoreBlueprint.BlueprintId);
                    restoreSlotError = ex.Message;
                }

                if (!string.IsNullOrEmpty(restoreSlotError))
                {
                    yield return new ChatStreamItem("Token", Token: $"Failed to restore Strategist state: {restoreSlotError}");
                }
                else
                {
                    yield return new ChatStreamItem("Token", Token: "Strategist session restored successfully.");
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

            // Gather attachment descriptions early
            var inlineAttachmentDescriptions = sessionDataDto.Messages
                .SelectMany(m => m.Contents)
                .Where(p => !string.IsNullOrWhiteSpace(p.Description))
                .Select(p => p.Description!.Trim())
                .ToList();

            // Refactored to non-blocking async DB fetch
            var persistedAttachmentDescriptions = await _db.Attachments
                .Where(a => a.SessionId == sessionDataDto.Id && !string.IsNullOrWhiteSpace(a.Description))
                .Select(a => a.Description!.Trim())
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var combinedAttachmentDescriptions = inlineAttachmentDescriptions
                .Concat(persistedAttachmentDescriptions)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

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

                    // Append attachment descriptions to context
                    if (combinedAttachmentDescriptions.Any())
                    {
                        turnContextChunks.AddRange(combinedAttachmentDescriptions);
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
            
            // Pre-load image attachment bytes for native vision processing
            var imageBase64Map = new Dictionary<string, (string MediaType, string Base64)>();
            try
            {
                var sessionAttachments = await _db.Attachments
                    .Where(a => a.SessionId == sessionDataDto.Id)
                    .AsNoTracking()
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                var basePath = _attachOpts.BasePath ?? "Attachments";
                if (!Path.IsPathRooted(basePath))
                {
                    basePath = Path.Combine(Directory.GetCurrentDirectory(), basePath);
                }

                foreach (var attachment in sessionAttachments)
                {
                    var mediaType = attachment.ContentType ?? "application/octet-stream";
                    if (mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        var physicalPath = Path.Combine(basePath, attachment.RelativePath);
                        if (File.Exists(physicalPath))
                        {
                            try
                            {
                                var bytes = await File.ReadAllBytesAsync(physicalPath, ct).ConfigureAwait(false);
                                
                                // Validate that the bytes look like a valid image file.
                                // This prevents corrupted or mislabeled files (e.g. a .cs file saved with image/ ContentType)
                                // from being sent to llama-server, which would cause mtmd decode failures.
                                if (bytes.Length < 12)
                                {
                                    _logger.LogWarning("Image attachment {AttachmentId} is too small ({Length} bytes) to be valid. Skipping.", attachment.Id, bytes.Length);
                                    continue;
                                }
                                
                                // Check magic bytes for common image formats
                                bool isValidImage = (bytes[0] == 0xFF && bytes[1] == 0xD8) || // JPEG
                                                    (bytes[0] == 0x89 && bytes[1] == 0x50) || // PNG
                                                    (bytes[0] == 0x47 && bytes[1] == 0x49) || // GIF
                                                    (bytes[0] == 0x52 && bytes[1] == 0x57) || // WebP (RIFF header)
                                                    (bytes[0] == 0x42 && bytes[1] == 0x4D);    // BMP
                                if (!isValidImage)
                                {
                                    _logger.LogWarning("Image attachment {AttachmentId} has invalid magic bytes for {MediaType}. Skipping. This may indicate a mislabeled file or corrupted data.", attachment.Id, mediaType);
                                    continue;
                                }
                                var base64 = Convert.ToBase64String(bytes);
                                imageBase64Map[attachment.Id] = (mediaType, base64);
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
            var toolsXml = _toolRegistryService.GetToolsForSystemPrompt();

            // Inject focus chain from active blueprint state
            try
            {
                var focusChainXml = _focusChainEngine.BuildFocusChainXml();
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
                toolsXml: toolsXml,
                useDeveloperRole: _llmSettings?.UseDeveloperRole ?? false,
                imageBase64Map: imageBase64Map
            ); 

            string fullContent = string.Empty;
            ServerMessage? errMsg = null;
            bool hasError = false;

            if (clientDto.modelSettings?.prompt?.stream == true)
            {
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

            // 3. Create completed assistant message
            var assistantDto = CreateAssistantDto(sessionDataDto.Id, fullContent, sessionDataDto.CurrentGhostIdentity);

            // 4. Save and enqueue persistence asynchronously
            sessionDataDto.Messages.Add(assistantDto);
            await EnqueuePersistMessageAsync(sessionDataDto.Id, assistantDto).ConfigureAwait(false);

            // 5. Broadcast final synced state to passive listeners in the group
            try
            {
                await _hub.Clients.Group(sessionDataDto.Id.ToString())
                    .SendAsync("MessageAdded", assistantDto, sessionDataDto.Id.ToString(), clientMessageId, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exCast)
            {
                _logger.LogWarning(exCast, "Assistant message group broadcast failed.");
            }

            // 6. Yield final completed assistant DTO back directly to Caller connection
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
    }
}