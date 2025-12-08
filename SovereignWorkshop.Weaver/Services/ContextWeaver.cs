using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Weaver.Interfaces;

namespace SovereignWorkshop.Weaver.Services
{
    // NOTE: This is a minimally adapted copy of the original ContextWeaver. It is intentionally
    // library-focused: it does not create service scopes to resolve EF DbContext types directly.
    // Host applications should provide implementations of IArchiveStore, ICodexService, etc., via DI.
    public class ContextWeaver : IContextWeaver
    {
        private readonly ISummarizer _summarizer;
        private readonly ILogger<ContextWeaver> _logger;
        private readonly IBackgroundTaskQueue _backgroundTaskQueue;
        private readonly ILLMClient _clientAdapter;
        private readonly ILibrarianClient? _librarianClient;
        private readonly bool _useExternalLibrarian;
        private const int DefaultArchiveRotationTokenLimit = 250_000;

        // Note: prefer constructor injection for dependencies so host can bind implementations.
        public ContextWeaver(
            ISummarizer summarizer,
            ILogger<ContextWeaver> logger,
            IBackgroundTaskQueue backgroundTaskQueue,
            ILLMClient clientAdapter,
            IContextSynthesizer synthesizer,
            IConfiguration configuration,
            ILibrarianClient? librarianClient = null)
        {
            _summarizer = summarizer ?? throw new ArgumentNullException(nameof(summarizer));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _backgroundTaskQueue = backgroundTaskQueue ?? throw new ArgumentNullException(nameof(backgroundTaskQueue));
            _clientAdapter = clientAdapter ?? throw new ArgumentNullException(nameof(clientAdapter));
            _librarianClient = librarianClient;
            _useExternalLibrarian = configuration?.GetValue<bool?>("Librarian:UseExternalLibrarian") ?? false;
        }

        public Task TriggerWeaveInBackgroundAsync(
            IReadOnlyList<ServerMessage> currentConversation,
            string? conversationId,
            Func<List<ServerMessage>, string?, int?, Task>? onArchived = null, int? targetTokenBudget = null,
            CancellationToken cancellationToken = default)
        {
            return _backgroundTaskQueue.EnqueueScopedAsync(async (sp, ct) =>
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

                    int overallTokenCount = -1;
                    try
                    {
                        overallTokenCount = await _summarizer.CountTokensForMessagesAsync(currentConversation, conversationId, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Token counting failed; fallback selection will be used.");
                    }

                    int targetTokens;
                    if (targetTokenBudget.HasValue && targetTokenBudget.Value > 0)
                    {
                        targetTokens = targetTokenBudget.Value;
                    }
                    else
                    {
                        targetTokens = overallTokenCount > 0
                            ? Math.Max(1, overallTokenCount / 2)
                            : DefaultArchiveRotationTokenLimit / 10;
                    }

                    var toArchive = await SelectArchiveBatchByTokenBudgetAsync(currentConversation, targetTokens, conversationId, ct).ConfigureAwait(false);
                    if (!toArchive.Any())
                    {
                        _logger.LogDebug("ContextWeaver: nothing selected for archiving.");
                        if (onArchived != null)
                            await onArchived(new List<ServerMessage>(), null, null).ConfigureAwait(false);
                        return;
                    }

                    // Persisting to archive store and embedding responsibilities are left to the host.
                    // The Weaver will produce the summary and then call out to ILibrarianClient (if configured),
                    // otherwise rely on host-provided ICodexService via DI.
                    string? batchSummary = null;
                    int? archivedTokenCount = null;
                    try
                    {
                        var (summaryText, tokenCount) = await _summarizer.SummarizeBatchAsync(toArchive, conversationId, ct).ConfigureAwait(false);
                        batchSummary = summaryText;
                        archivedTokenCount = tokenCount;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Batch summarization failed; continuing without summary.");
                    }

                    if (!string.IsNullOrWhiteSpace(batchSummary))
                    {
                        // If external Librarian configured, send intake; host will ensure ILibrarianClient uses resilient policies.
                        if (_useExternalLibrarian && _librarianClient != null)
                        {
                            try
                            {
                                var intakeReq = new IntakeRequest
                                {
                                    SummaryCandidate = batchSummary,
                                    CollectionName = !string.IsNullOrWhiteSpace(conversationId) ? $"weave-summary-{conversationId}" : $"weave-summary-{DateTime.UtcNow:yyyyMMddHHmmss}",
                                    SourceId = conversationId
                                };

                                try
                                {
                                    var resp = await _librarianClient.IntakeAsync(intakeReq, CancellationToken.None)
                                        .ConfigureAwait(false);
                                    if (!resp.IsSuccessStatusCode)
                                    {
                                        _logger.LogWarning(
                                            "ContextWeaver: Librarian intake returned non-success {StatusCode}",
                                            resp.StatusCode);
                                    }
                                    else
                                    {
                                        _logger.LogInformation(
                                            "ContextWeaver: Librarian accepted intake for conversation {ConversationId}",
                                            conversationId);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex, "ContextWeaver: Librarian intake failed.");
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "ContextWeaver: Failed to queue Librarian intake call.");
                            }
                        }
                        else
                        {
                            // If host prefers local embedding, it should provide an ICodexService bound in DI.
                            // Weaver will not call ICodexService directly here to remain agnostic in the library.
                            _logger.LogDebug("ContextWeaver: batch summary produced; host may persist/embed it as desired.");
                        }
                    }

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
                if (msg.DoNotSummarize) continue;

                int tokensForMsg = -1;
                try
                {
                    tokensForMsg = await _summarizer.CountTokensForMessagesAsync(new List<ServerMessage> { msg }, conversationId, ct).ConfigureAwait(false);
                }
                catch
                {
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
}