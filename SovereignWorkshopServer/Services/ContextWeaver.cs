using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Utils.BackgroundQueue;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Clients;


#pragma warning disable SKEXP0060

public class ContextWeaver : IContextWeaver
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISummarizer _summarizer;
    private readonly ILogger<ContextWeaver> _logger;
    private readonly IBackgroundTaskQueue _backgroundTaskQueue;
    private readonly ILLMClient _clientAdapter;
    private readonly Kernel _kernel;
    private readonly IContextSynthesizer _synthesizer;
    private readonly ILibrarianClient? _librarianClient;
    private readonly bool _useExternalLibrarian;
    private const int DefaultArchiveRotationTokenLimit = 250_000;

    public ContextWeaver(
        IServiceScopeFactory scopeFactory,
        ISummarizer summarizer,
        ILogger<ContextWeaver> logger,
        IBackgroundTaskQueue backgroundTaskQueue,
        ILLMClient clientAdapter,
        Kernel kernel,
        IConfiguration configuration,
        ILibrarianClient? librarianClient = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _summarizer = summarizer ?? throw new ArgumentNullException(nameof(summarizer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _backgroundTaskQueue = backgroundTaskQueue ?? throw new ArgumentNullException(nameof(backgroundTaskQueue));
        _clientAdapter = clientAdapter ?? throw new ArgumentNullException(nameof(clientAdapter));
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        // Note: Keep constructor compatible with DI registration in Program.cs.
        // The IContextSynthesizer will be resolved from the scope factory when available.
        _synthesizer =
            scopeFactory?.CreateScope().ServiceProvider.GetService(typeof(IContextSynthesizer)) as IContextSynthesizer
            ?? throw new InvalidOperationException("IContextSynthesizer is required but not registered.");

        _librarianClient = librarianClient;
        _useExternalLibrarian = configuration?.GetValue<bool?>("Librarian:UseExternalLibrarian") ?? false;
    }

    public Task TriggerWeaveInBackgroundAsync(
        IReadOnlyList<ServerMessage> currentConversation,
        string? conversationId,
        Func<List<ServerMessage>, string?, int?, Task>? onArchived = null,
        CancellationToken cancellationToken = default)
    {
        return _backgroundTaskQueue.EnqueueAsync(async (ct) =>
        {
            try
            {
                if (currentConversation == null || currentConversation.Count == 0)
                {
                    _logger.LogDebug("ContextWeaver: no messages to consider.");
                    if (onArchived != null)
                        await onArchived(new List<ServerMessage>(), null, null).ConfigureAwait(false);
                    return;
                }

                // 1) Decide what to archive (uses summarizer for token counting)
                int overallTokenCount = -1;
                try
                {
                    overallTokenCount = await _summarizer
                        .CountTokensForMessagesAsync(currentConversation, conversationId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Token counting failed; fallback selection will be used.");
                }

                var targetTokens = overallTokenCount > 0
                    ? Math.Max(1, overallTokenCount / 2)
                    : DefaultArchiveRotationTokenLimit / 10;
                var toArchive =
                    await SelectArchiveBatchByTokenBudgetAsync(currentConversation, targetTokens, conversationId, ct)
                        .ConfigureAwait(false);

                if (!toArchive.Any())
                {
                    _logger.LogDebug("ContextWeaver: nothing selected for archiving.");
                    if (onArchived != null)
                        await onArchived(new List<ServerMessage>(), null, null).ConfigureAwait(false);
                    return;
                }

                // 2) Persist atomically: create volume + append lines + append rolling summary inside one DB transaction.
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var archiveStore = scope.ServiceProvider.GetRequiredService<IArchiveStore>();

                // Begin transaction
                await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                ArchiveVolumeInfo volumeInfo;
                try
                {
                    // Create volume (resolved archiveStore will use the same scoped DbContext instance)
                    volumeInfo = await archiveStore.CreateArchiveVolumeAsync(conversationId, ct).ConfigureAwait(false);

                    var jsonOptions = new System.Text.Json.JsonSerializerOptions
                    {
                        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                    };

                    foreach (var msg in toArchive)
                    {
                        var dto = msg;
                        if (dto.IsTransient && dto.AttachmentBookmarks?.Count > 0)
                        {
                            dto = dto with { AttachmentBookmarks = null };
                        }

                        var line = System.Text.Json.JsonSerializer.Serialize<ServerMessage>(dto, jsonOptions);
                        await archiveStore.AppendToVolumeAsync(volumeInfo.VolumeId, line, ct).ConfigureAwait(false);
                    }

                    // Summarize and persist rolling summary inside the same transaction
                    string? batchSummary = null;
                    int? archivedTokenCount = null;
                    try
                    {
                        var (summaryText, tokenCount) = await _summarizer
                            .SummarizeBatchAsync(toArchive, conversationId, ct).ConfigureAwait(false);
                        batchSummary = summaryText;
                        archivedTokenCount = tokenCount;

                        if (!string.IsNullOrWhiteSpace(batchSummary))
                        {
                            await archiveStore.AppendRollingSummaryAsync(conversationId, batchSummary, ct)
                                .ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Batch summarization failed; continuing without summary.");
                    }
                    
                    // Commit transaction only after all writes succeed
                    await tx.CommitAsync(ct).ConfigureAwait(false);

                    // 3) Embed the summary and store it in the vector database or send to external Librarian
                    if (!string.IsNullOrWhiteSpace(batchSummary))
                    {
                        // Attempt to resolve a session-specific collection name (if available)
                        string? resolvedCollectionName = null;
                        if (!string.IsNullOrWhiteSpace(conversationId) && Guid.TryParse(conversationId, out var sessionId))
                        {
                            try
                            {
                                // Try to fetch session row and read CodexCollectionName directly from the SessionEntity.
                                var sessionEntity = await db.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct).ConfigureAwait(false);
                                if (sessionEntity != null)
                                {
                                    resolvedCollectionName = sessionEntity.CodexCollectionName;
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug(ex, "ContextWeaver: unable to resolve session collection name; falling back to default naming.");
                            }
                        }

                        if (_useExternalLibrarian && _librarianClient != null)
                        {
                            try
                            {
                                _logger.LogInformation("ContextWeaver: sending summary to external Librarian for ingestion.");
                                // Fire-and-forget the intake call but log result when available
                                var intakeReq = new SovereignWorkshop.Librarian.Models.IntakeRequest
                                {
                                    SummaryCandidate = batchSummary,
                                    // prefer resolvedCollectionName if available, otherwise use deterministic default per session
                                    CollectionName = !string.IsNullOrWhiteSpace(resolvedCollectionName)
                                        ? resolvedCollectionName
                                        : (!string.IsNullOrWhiteSpace(conversationId) ? $"weave-summary-{conversationId}" : $"weave-summary-{DateTime.UtcNow:yyyyMMddHHmmss}"),
                                    SourceId = conversationId
                                };

                                _ = Task.Run(async () =>
                                {
                                    try
                                    {
                                        var resp = await _librarianClient.IntakeAsync(intakeReq, CancellationToken.None).ConfigureAwait(false);
                                        if (!resp.IsSuccessStatusCode)
                                        {
                                            _logger.LogWarning("ContextWeaver: Librarian intake returned non-success {StatusCode}", resp.StatusCode);
                                        }
                                        else
                                        {
                                            _logger.LogInformation("ContextWeaver: Librarian accepted intake for conversation {ConversationId}", conversationId);
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogError(ex, "ContextWeaver: Librarian intake failed.");
                                    }
                                });
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "ContextWeaver: Failed to queue Librarian intake call.");
                            }
                        }
                        else
                        {
                            // Local embedding path (existing behavior) — keep calling ICodexService
                            if (Guid.TryParse(conversationId, out var sessionIdLocal))
                            {
                                try
                                {
                                    _logger.LogInformation("ContextWeaver: Embedding summary for session {SessionId}", sessionIdLocal);

                                    var codexService = scope.ServiceProvider.GetRequiredService<ICodexService>();
                                    var summaryFileName = $"weave-summary-{DateTime.UtcNow:yyyyMMddHHmmss}.md";
                                    var collectionName = !string.IsNullOrWhiteSpace(resolvedCollectionName)
                                        ? resolvedCollectionName
                                        : $"weave-summary-{sessionIdLocal}";

                                    await codexService.SaveAndEmbedCodexAsync(sessionIdLocal, collectionName, summaryFileName,
                                            batchSummary!, ct: ct)
                                        .ConfigureAwait(false);

                                    _logger.LogInformation(
                                        "ContextWeaver: Successfully embedded summary for session {SessionId}", sessionIdLocal);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex, "ContextWeaver: Failed to embed summary for session {SessionId}",
                                        sessionIdLocal);
                                    // Do not rethrow; continue.
                                }
                            }
                            else
                            {
                                _logger.LogWarning(
                                    "ContextWeaver: Could not embed summary because conversationId '{ConversationId}' is not a valid Guid.",
                                    conversationId);
                            }
                        }
                    }
                    // Invoke callback outside transaction
                    if (onArchived != null)
                    {
                        try
                        {
                            await onArchived(toArchive, batchSummary, archivedTokenCount).ConfigureAwait(false);
                        }
                        catch (Exception cbEx)
                        {
                            _logger.LogWarning(cbEx, "onArchived callback failed.");
                        }
                    }
                }
                catch
                {
                    // Rollback will occur automatically on dispose if not committed.
                    _logger.LogWarning("ContextWeaver: transaction failed, rolled back.");
                    throw;
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("ContextWeaver cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ContextWeaver failed unexpectedly.");
                _backgroundTaskQueue.ReportError(ex);
            }
        });
    }

    // Select a contiguous batch of messages from the start of the provided conversation
    // whose estimated token count is approximately limited by targetTokens.
    private async Task<List<ServerMessage>> SelectArchiveBatchByTokenBudgetAsync(
        IReadOnlyList<ServerMessage> conversation,
        int targetTokens,
        string? conversationId,
        CancellationToken ct = default)
    {
        var toArchive = new List<ServerMessage>();
        var running = 0;

        for (int i = 0; i < conversation.Count; i++)
        {
            var msg = conversation[i];
            if (msg.DoNotSummarize) continue; // never archive sacred

            // Get token count for this single message (ask summarizer)
            int tokensForMsg = -1;
            try
            {
                // _summarizer expects an IReadOnlyList or a List depending on implementation.
                // We pass a list with a single item to be safe.
                tokensForMsg = await _summarizer
                    .CountTokensForMessagesAsync(new List<ServerMessage> { msg }, conversationId, ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                // fallback estimate: text length / 4
                tokensForMsg = Math.Max(1, (msg.Contents?.Sum(p => p.Text?.Length ?? 0) ?? 0) / 4);
            }

            if (running + tokensForMsg > targetTokens && toArchive.Count > 0)
            {
                break;
            }

            running += tokensForMsg;
            toArchive.Add(msg);

            if (running >= targetTokens)
                break;
        }

        return toArchive;
    }
}