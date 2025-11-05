using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel.Connectors.OpenAI;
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
        IReadOnlyList<ServerMessage> currentConversation, ModelSettings? modelSettings = null, CancellationToken ct = default)
    {
        if (rawContextChunks == null || !rawContextChunks.Any()) return string.Empty;

        const string goal = """
                            Given a user's query and a list of retrieved context chunks, your goal is to create a single, concise, and relevant context block to help answer the query.
                            You must first synthesize the chunks into a coherent narrative, then condense the result to be under 1500 tokens, and finally format it as a single block of text.
                            """;

        // Read optional synthesis settings supplied by the client; fall back to safe defaults
        var synthSettings = modelSettings?.ContextSynthesis;
        var synthTemperature = synthSettings?.Temperature ?? 0.15f; // low by default for deterministic synthesis
        var synthMaxTokens = synthSettings?.MaxOutputTokens ?? 1500;
        var preferKernel = synthSettings?.PreferKernel ?? true;
        var injectedTokenBudget = synthSettings?.InjectedContextTokenBudget;

        // Build a minimal ChatHistory for the kernel chat completion service:
        // - one system message with the concise goal
        // - one user message with the retrieved chunks + user query
        // Do NOT pass the full session history here.
        try
        {
            _logger.LogDebug("ContextWeaver: invoking kernel chat completion with FunctionChoiceBehavior.Auto()");


             // Try to resolve the Kernel chat completion service. If it's not registered (e.g. when Vertex is used
            // and Kernel wasn't configured with a chat provider), fall back to using the configured ILLMClient.
            IChatCompletionService? chatService = null;
            try
            {
                if (preferKernel) // honor client preference but still catch not-registered case
                {
                    chatService = _kernel.GetRequiredService<IChatCompletionService>();
                }
            }
            catch (Exception svcEx)
            {
                _logger.LogDebug(svcEx, "ContextWeaver: Kernel IChatCompletionService not available; will fall back to ILLMClient.");
            }

            if (chatService != null)
            {
                var history = new ChatHistory();
                history.AddMessage(AuthorRole.System, goal);
                // If the lightweight ContextProcessingPlugin is available, use it to produce a
                // compact user payload. Calling the static helper is lightweight and keeps the
                // Kernel plugin available for planner-based expansion later.
                // Build a short "recent exchange" block from the conversation to preserve tone:
                // find the most recent assistant message and the user message immediately before it (if present).
                string recentExchange = string.Empty;
                try
                {
                    // Exclude system messages and build an indexed list of recent non-system messages.
                    var prior = currentConversation?
                        .Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (prior != null && prior.Count > 0)
                    {
                        // Find last assistant message index by scanning backwards.
                        int lastAssistantIndex = -1;
                        for (int i = prior.Count - 1; i >= 0; i--)
                        {
                            if (string.Equals(prior[i].SemanticRole, "assistant", StringComparison.OrdinalIgnoreCase))
                            {
                                lastAssistantIndex = i;
                                break;
                            }
                        }

                        if (lastAssistantIndex >= 0)
                        {
                            // Find the user message immediately before that assistant message (scan backwards).
                            int userBeforeIndex = -1;
                            for (int j = lastAssistantIndex - 1; j >= 0; j--)
                            {
                                if (string.Equals(prior[j].SemanticRole, "user", StringComparison.OrdinalIgnoreCase))
                                {
                                    userBeforeIndex = j;
                                    break;
                                }
                            }

                            var assistantText = string.Join(" ", prior[lastAssistantIndex].Contents.Select(c => c.Text));
                            var userBeforeText = userBeforeIndex >= 0 ? string.Join(" ", prior[userBeforeIndex].Contents.Select(c => c.Text)) : string.Empty;
                            recentExchange = $"Recent exchange (for tone/context):\nUser: {userBeforeText}\nAssistant: {assistantText}";
                        }
                    }
                }
                catch
                {
                    recentExchange = string.Empty;
                }

                var userPayload = Plugins.ContextProcessingPlugin.SynthesizeContext(userQuery, rawContextChunks);
                if (!string.IsNullOrWhiteSpace(recentExchange))
                {
                    userPayload += "\n\n" + recentExchange;
                }
                history.AddMessage(AuthorRole.User, userPayload);

                // Request function-calling behavior: allow the model to choose and invoke functions if appropriate.
                var execSettings = new OpenAIPromptExecutionSettings
                {
                    FunctionChoiceBehavior = FunctionChoiceBehavior.Auto()
                };

                // Apply synthesis settings from client (if present) into execSettings via prompt parameters where possible.
                // The Kernel PromptExecutionSettings may not expose temperature/maxTokens directly depending on provider;
                // we set the sensible defaults above and rely on kernel-provider mapping if available.
                try
                {
                    execSettings.MaxTokens = synthMaxTokens;
                    execSettings.Temperature = synthTemperature;
                }
                catch
                {
                    // Some Kernel versions/providers might not support those setters; ignore if unavailable.
                }

                var result = await chatService.GetChatMessageContentAsync(history, execSettings, _kernel, ct).ConfigureAwait(false);
                var processedContent = result?.Content ?? string.Empty;

                _logger.LogInformation("ContextWeaver: chat completion finished. Produced length={Len}", processedContent.Length);

                if (string.IsNullOrWhiteSpace(processedContent))
                {
                    _logger.LogWarning("ContextWeaver: chat completion returned empty content; falling back to concatenation.");
                    return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
                }

                // If an injected token budget was provided, consider truncating the synthesized content
                // conservatively by approximate characters -> token heuristic (4 chars per token).
                if (injectedTokenBudget.HasValue)
                {
                    var maxChars = injectedTokenBudget.Value * 4;
                    if (processedContent.Length > maxChars)
                    {
                        processedContent = processedContent.Substring(0, Math.Max(0, maxChars));
                        _logger.LogInformation("ContextWeaver: truncated synthesized context to injected token budget ({Budget} tokens approx).", injectedTokenBudget.Value);
                    }
                }

                return processedContent;
            }
            else
            {
                // Fallback: use ILLMClient to synthesize the context. Build a minimal LLMRequest (system + user)
                _logger.LogDebug("ContextWeaver: falling back to ILLMClient for synthesis.");

                var userPayload = $"Context: {string.Join("\n---\n", rawContextChunks)}\n\nUser Query: {userQuery}";
                // Attach a brief recent exchange from the conversation to help preserve tone.
                try
                {
                    var prior = currentConversation?
                        .Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (prior != null && prior.Count > 0)
                    {
                        int lastAssistantIndex = -1;
                        for (int i = prior.Count - 1; i >= 0; i--)
                        {
                            if (string.Equals(prior[i].SemanticRole, "assistant", StringComparison.OrdinalIgnoreCase))
                            {
                                lastAssistantIndex = i;
                                break;
                            }
                        }

                        if (lastAssistantIndex >= 0)
                        {
                            int userBeforeIndex = -1;
                            for (int j = lastAssistantIndex - 1; j >= 0; j--)
                            {
                                if (string.Equals(prior[j].SemanticRole, "user", StringComparison.OrdinalIgnoreCase))
                                {
                                    userBeforeIndex = j;
                                    break;
                                }
                            }

                            var assistantText = string.Join(" ", prior[lastAssistantIndex].Contents.Select(c => c.Text));
                            var userBeforeText = userBeforeIndex >= 0 ? string.Join(" ", prior[userBeforeIndex].Contents.Select(c => c.Text)) : string.Empty;
                            userPayload += $"\n\nRecent exchange (for tone/context):\nUser: {userBeforeText}\nAssistant: {assistantText}";
                        }
                    }
                }
                catch
                {
                    // ignore recent-exchange building failures and continue
                }

                var history = new List<LLMMessage>
                {
                    new LLMMessage { Role = "system", Content = goal },
                    new LLMMessage { Role = "user", Content = userPayload }
                };

                var llmRequest = new LLMRequest
                {
                    History = history,
                    // map context synthesis settings into the model settings for the synthesis call
                    ModelSettings = new ModelSettings
                    {
                        Prompt = new PromptSettings
                        {
                            Temperature = synthTemperature,
                            MaxTokens = synthMaxTokens
                        }
                    }
                };

                var llmResult = await _clientAdapter.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                var processedContent = llmResult?.Content ?? string.Empty;

                _logger.LogInformation("ContextWeaver: ILLMClient synthesis finished. Produced length={Len}", processedContent.Length);

                if (string.IsNullOrWhiteSpace(processedContent))
                {
                    _logger.LogWarning("ContextWeaver: ILLMClient returned empty content; falling back to concatenation.");
                    return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
                }

                if (injectedTokenBudget.HasValue)
                {
                    var maxChars = injectedTokenBudget.Value * 4;
                    if (processedContent.Length > maxChars)
                    {
                        processedContent = processedContent.Substring(0, Math.Max(0, maxChars));
                        _logger.LogInformation("ContextWeaver: truncated synthesized context to injected token budget ({Budget} tokens approx).", injectedTokenBudget.Value);
                    }
                }

                return processedContent;
            }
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