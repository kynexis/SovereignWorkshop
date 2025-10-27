using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Utils.BackgroundQueue;

namespace SovereignWorkshopServer.Services;

/* TODO: 1) [DONE] Refactor TriggerWeaveInBackgroundAsync to use BackgroundQueue instead of Task.Run.
         2) Change Database Schema from ConversationId = SessionId to something more specific/understandable
            Add ForeignKey relationship between ConversationId and SessionId?
         3) Update chunking logic */

public class ContextWeaver : IContextWeaver
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISummarizer _summarizer;
    private readonly ILogger<ContextWeaver> _logger;
    private readonly IBackgroundTaskQueue _backgroundTaskQueue;
    private const int DefaultArchiveRotationTokenLimit = 250_000;

    public ContextWeaver(
        IServiceScopeFactory scopeFactory,
        ISummarizer summarizer,
        ILogger<ContextWeaver> logger,
        IBackgroundTaskQueue backgroundTaskQueue)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _summarizer = summarizer ?? throw new ArgumentNullException(nameof(summarizer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _backgroundTaskQueue = backgroundTaskQueue ?? throw new ArgumentNullException(nameof(backgroundTaskQueue));
    }

    public Task TriggerWeaveInBackgroundAsync(
        IReadOnlyList<GhostChatMessageDto> currentConversation,
        string? conversationId,
        Func<List<GhostChatMessageDto>, string?, int?, Task>? onArchived = null,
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
                        await onArchived(new List<GhostChatMessageDto>(), null, null).ConfigureAwait(false);
                    return;
                }

                // 1) Decide what to archive (uses summarizer for token counting)
                int overallTokenCount = -1;
                try
                {
                    overallTokenCount = await _summarizer.CountTokensForMessagesAsync(currentConversation, conversationId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Token counting failed; fallback selection will be used.");
                }

                var targetTokens = overallTokenCount > 0 ? Math.Max(1, overallTokenCount / 2) : DefaultArchiveRotationTokenLimit / 10;
                var toArchive = await SelectArchiveBatchByTokenBudgetAsync(currentConversation, targetTokens, conversationId, ct).ConfigureAwait(false);

                if (!toArchive.Any())
                {
                    _logger.LogDebug("ContextWeaver: nothing selected for archiving.");
                    if (onArchived != null)
                        await onArchived(new List<GhostChatMessageDto>(), null, null).ConfigureAwait(false);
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

                    var jsonOptions = new System.Text.Json.JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

                    foreach (var msg in toArchive)
                    {
                        var dto = msg;
                        if (dto.IsTransient && dto.AttachmentBookmarks?.Count > 0)
                        {
                            dto = dto with { AttachmentBookmarks = null };
                        }

                        var line = System.Text.Json.JsonSerializer.Serialize(dto, jsonOptions);
                        await archiveStore.AppendToVolumeAsync(volumeInfo.VolumeId, line, ct).ConfigureAwait(false);
                    }

                    // Summarize and persist rolling summary inside the same transaction
                    string? batchSummary = null;
                    int? archivedTokenCount = null;
                    try
                    {
                        var (summaryText, tokenCount) = await _summarizer.SummarizeBatchAsync(toArchive, conversationId, ct).ConfigureAwait(false);
                        batchSummary = summaryText;
                        archivedTokenCount = tokenCount;

                        if (!string.IsNullOrWhiteSpace(batchSummary))
                        {
                            await archiveStore.AppendRollingSummaryAsync(conversationId, batchSummary, ct).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Batch summarization failed; continuing without summary.");
                    }

                    // Commit transaction only after all writes succeed
                    await tx.CommitAsync(ct).ConfigureAwait(false);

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

    // Simple selection: iterate oldest->newest and include messages until token budget reached.
    // Uses summarizer.CountTokensForMessagesAsync for accuracy when available.
    private async Task<List<GhostChatMessageDto>> SelectArchiveBatchByTokenBudgetAsync(
        IReadOnlyList<GhostChatMessageDto> conversation,
        int targetTokens,
        string? conversationId,
        CancellationToken cancellationToken)
    {
        var toArchive = new List<GhostChatMessageDto>();
        var running = 0;

        for (int i = 0; i < conversation.Count; i++)
        {
            var msg = conversation[i];
            if (msg.DoNotSummarize) continue; // never archive sacred

            // Get token count for this single message (ask summarizer)
            int tokensForMsg = -1;
            try
            {
                tokensForMsg = await _summarizer.CountTokensForMessagesAsync(new[] { msg }, conversationId, cancellationToken)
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