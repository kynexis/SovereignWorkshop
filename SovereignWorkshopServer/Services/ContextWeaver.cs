using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Utils.BackgroundQueue;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Services.Adapters;
using SovereignWorkshopServer.Models.Requests;

#pragma warning disable SKEXP0060

namespace SovereignWorkshopServer.Services;

/* TODO: Change Database Schema from ConversationId = SessionId to something more specific/understandable
         Add ForeignKey relationship between ConversationId and SessionId?
         Update chunking logic */

public class ContextWeaver : IContextWeaver
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISummarizer _summarizer;
    private readonly ILogger<ContextWeaver> _logger;
    private readonly IBackgroundTaskQueue _backgroundTaskQueue;
    private readonly ILLMClient _clientAdapter;
    private readonly Kernel _kernel;
    private const int DefaultArchiveRotationTokenLimit = 250_000;

    public ContextWeaver(
        IServiceScopeFactory scopeFactory,
        ISummarizer summarizer,
        ILogger<ContextWeaver> logger,
        IBackgroundTaskQueue backgroundTaskQueue,
        ILLMClient clientAdapter,
        Kernel kernel)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _summarizer = summarizer ?? throw new ArgumentNullException(nameof(summarizer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _backgroundTaskQueue = backgroundTaskQueue ?? throw new ArgumentNullException(nameof(backgroundTaskQueue));
        _clientAdapter = clientAdapter ?? throw new ArgumentNullException(nameof(clientAdapter));
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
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


                    // 3) Embed the summary and store it in the vector database

                    if (!string.IsNullOrWhiteSpace(batchSummary))

                    {
                        if (Guid.TryParse(conversationId, out var sessionId))

                        {
                            try

                            {
                                _logger.LogInformation("ContextWeaver: Embedding summary for session {SessionId}",
                                    sessionId);

                                var codexService = scope.ServiceProvider.GetRequiredService<ICodexService>();

                                // ICodexService.SaveAndEmbedCodexAsync requires (sessionId, fileName, content, CancellationToken).
                                // Generate a deterministic filename for this rolling summary and pass the cancellation token.
                                var summaryFileName = $"weave-summary-{DateTime.UtcNow:yyyyMMddHHmmss}.md";
                                // TODO: Use a more descriptive name for the collection.
                                var collectionName = $"weave-summary-{sessionId}";
                                
                                await codexService.SaveAndEmbedCodexAsync(sessionId, collectionName, summaryFileName, batchSummary!, ct: ct)
                                    .ConfigureAwait(false);


                                _logger.LogInformation(
                                    "ContextWeaver: Successfully embedded summary for session {SessionId}", sessionId);
                            }

                            catch (Exception ex)

                            {
                                _logger.LogError(ex, "ContextWeaver: Failed to embed summary for session {SessionId}",
                                    sessionId);

                                // Do not rethrow; the archival was successful, and we don't want to fail the whole background task.
                            }
                        }

                        else

                        {
                            _logger.LogWarning(
                                "ContextWeaver: Could not embed summary because conversationId '{ConversationId}' is not a valid Guid.",
                                conversationId);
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

    public async Task<string> ProcessAndInjectContextAsync(List<string> rawContextChunks, string userQuery,
        IReadOnlyList<ServerMessage> currentConversation, CancellationToken ct = default)
    {
        if (rawContextChunks == null || !rawContextChunks.Any()) return string.Empty;

        const string goal = """
                            Given a user's query and a list of retrieved context chunks, your goal is to create a single, concise, and relevant context block to help answer the query.
                            You must first synthesize the chunks into a coherent narrative, then condense the result to be under 1500 tokens, and finally format it as a single block of text.
                            """;

        // Build a minimal ChatHistory for the kernel chat completion service:
        // - one system message with the concise goal
        // - one user message with the retrieved chunks + user query
        // Do NOT pass the full session history here.
        try
        {
            _logger.LogDebug("ContextWeaver: invoking kernel chat completion with FunctionChoiceBehavior.Auto()");

            var chatService = _kernel.GetRequiredService<IChatCompletionService>();

            var history = new ChatHistory();
            history.AddMessage(AuthorRole.System, goal);
            var userPayload = $"Context: {string.Join("\n---\n", rawContextChunks)}\n\nUser Query: {userQuery}";
            history.AddMessage(AuthorRole.User, userPayload);

            // Request function-calling behavior: allow the model to choose and invoke functions if appropriate.
            var execSettings = new PromptExecutionSettings
            {
                FunctionChoiceBehavior = FunctionChoiceBehavior.Auto()
            };

            var result = await chatService.GetChatMessageContentAsync(history, execSettings, _kernel, ct).ConfigureAwait(false);
            var processedContent = result?.Content ?? string.Empty;

            _logger.LogInformation("ContextWeaver: chat completion finished. Produced length={Len}", processedContent.Length);

            if (string.IsNullOrWhiteSpace(processedContent))
            {
                _logger.LogWarning("ContextWeaver: chat completion returned empty content; falling back to concatenation.");
                return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
            }

            return processedContent;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ContextWeaver: chat completion failed; falling back to concatenation.");
            return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
        }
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