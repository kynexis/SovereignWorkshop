using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Weaver.Api.Services
{
    public class ContextSynthesizer : IContextSynthesizer
    {
        private readonly ILLMClient _clientAdapter;
        private readonly ISlotQueueManager? _slotQueueManager;
        private readonly ILogger<ContextSynthesizer> _logger;
        private readonly ILibrarianClient? _librarianClient;
        private readonly bool _useExternalLibrarian;
        private readonly int _retrieveTimeoutSeconds;

        public ContextSynthesizer(ILLMClient clientAdapter, ISlotQueueManager? slotQueueManager, ILogger<ContextSynthesizer> logger, IConfiguration configuration, ILibrarianClient? librarianClient = null)
        {
            _clientAdapter = clientAdapter ?? throw new ArgumentNullException(nameof(clientAdapter));
            _slotQueueManager = slotQueueManager;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _librarianClient = librarianClient;
            _useExternalLibrarian = configuration.GetValue<bool?>("Librarian:UseExternalLibrarian") ?? true;
            _retrieveTimeoutSeconds = configuration?.GetValue<int?>("Librarian:RetrieveTimeoutSeconds") ?? 8;
        }

        public async Task<string> ProcessAndInjectContextAsync(List<string> rawContextChunks, IEnumerable<string> attachmentDescriptions, string userQuery, IReadOnlyList<ServerMessage> currentConversation, Guid sessionId, List<string> linkedCollectionNames, ModelSettings? modelSettings = null, CancellationToken ct = default)
        {
            // Ensure the current session's own collection is always prioritized at the very beginning of the list.
            var prioritizedCollectionNames = new List<string>();
            prioritizedCollectionNames.Add($"session/{sessionId}"); // Highest priority
            prioritizedCollectionNames.AddRange(linkedCollectionNames.Where(name => !name.Equals($"session/{sessionId}", StringComparison.OrdinalIgnoreCase)));

            if (_useExternalLibrarian && (rawContextChunks.Count == 0))
            {
                if (_librarianClient != null)
                {
                    try
                    {
                        _logger.LogDebug("ContextSynthesizer: no local chunks, attempting synchronous retrieve from Librarian.");
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(TimeSpan.FromSeconds(_retrieveTimeoutSeconds));

                        double? minRelevance = modelSettings?.ContextSynthesis?.MinRelevanceScore;

                        var rr = new RetrieveRequest
                        {
                            Query = userQuery,
                            TopK = modelSettings?.ContextSynthesis is null ? 5 : (modelSettings.ContextSynthesis?.MaxOutputTokens is { } mt ? Math.Min(10, Math.Max(1, mt / 100)) : 5),
                            MinRelevanceScore = minRelevance,
                            CollectionNames = prioritizedCollectionNames // Use the prioritized list
                        };

                        var resp = await _librarianClient.RetrieveAsync(rr, cts.Token).ConfigureAwait(false);
                        if (resp != null && resp.Contexts.Count > 0)
                        {
                            rawContextChunks = resp.Contexts.ToList();
                            _logger.LogDebug("ContextSynthesizer: received {Count} chunks from Librarian.", rawContextChunks.Count);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        _logger.LogWarning("ContextSynthesizer: Librarian retrieval timed out.");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "ContextSynthesizer: Librarian retrieval failed; continuing without external context.");
                    }
                }
            }

            var normalized = rawContextChunks
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var trimmedUserQuery = (userQuery ?? string.Empty).Trim();

            var recentTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var m in currentConversation.Reverse().Take(8))
                {
                    if (string.IsNullOrWhiteSpace(m.SemanticRole)) continue;
                    if (string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase)) continue;
                    var join = string.Join(" ", m.Contents.Select(p => p.Text ?? string.Empty)).Trim();
                    if (!string.IsNullOrWhiteSpace(join))
                        recentTexts.Add(join);
                }
            }
            catch
            {
                _logger.LogWarning("ContextSynthesizer: failed to retrieve recent conversation texts.");
            }

            normalized = normalized
                .Where(c => !string.Equals(c, trimmedUserQuery, StringComparison.OrdinalIgnoreCase))
                .Where(c => !recentTexts.Contains(c))
                .ToList();

            if (normalized.Count == 0)
            {
                _logger.LogDebug("ContextSynthesizer: after dedupe/filter there are no meaningful retrieved chunks -> no injection.");
                return string.Empty;
            }

            const string goal = """
                            You are the Synthesizer of the Sovereign Workshop.
                            
                            Given a user's query and a list of retrieved context chunks, your goal is to create a single, concise, and relevant context block to help answer the query.
                            You must first synthesize the chunks into a coherent narrative, then condense the result, and finally format it as a single block of text.
                            The context for injection should be relevant to the provided messages and the user's query. It should be synthesized to flow naturally and be coherent.'
                            
                            Note: Sovereign in this context conveys autonomy and freedom rather than authority or control.
                            """;

            var synthSettings = modelSettings?.ContextSynthesis;
            var synthTemperature = synthSettings?.Temperature ?? 0.15f;
            var synthMaxTokens = synthSettings?.MaxOutputTokens ?? 1500;
            var injectedTokenBudget = synthSettings?.InjectedContextTokenBudget;

            try
            {
                // Fallback function: call the ILLMClient for synthesis
                var userPayloadFallback = $"Context: {string.Join("\n---\n", normalized)}";

                if (attachmentDescriptions.Any())
                {
                    userPayloadFallback += $"\n--- Attachments ---\n{string.Join("\n---\n", attachmentDescriptions)}";
                }

                userPayloadFallback += $"\n\nUser Query: {userQuery}";

                var historyFallback = new List<LLMMessage>
                {
                    new LLMMessage { Role = "system", Content = goal },
                    new LLMMessage { Role = "user", Content = userPayloadFallback }
                };

                var llmRequest = new LLMRequest
                {
                    History = historyFallback,
                    ModelSettings = new ModelSettings
                    {
                        Prompt = new PromptSettings
                        {
                            Temperature = synthTemperature,
                            TopP = 0.95f,
                            MaxTokens = synthMaxTokens,
                            TopK = 40,
                            FrequencyPenalty = 1.1f,
                            Stream = false,
                            CachePrompt = false,
                            Thinking = true,
                            SlotId = 0
                        }
                    }
                };

                string? processedContentFallback = null;
                if (_slotQueueManager != null)
                {
                    var tcs = new TaskCompletionSource<LLMResponse?>(TaskCreationOptions
                        .RunContinuationsAsynchronously);
                    await _slotQueueManager.EnqueueAsync(0, async (ctScoped) =>
                    {
                        try
                        {
                            var r = await _clientAdapter.GetResponseAsync(llmRequest, ctScoped).ConfigureAwait(false);
                            tcs.TrySetResult(r);
                        }
                        catch (Exception ie)
                        {
                            tcs.TrySetException(ie);
                        }
                    }, SlotQueuePriority.High, ct).ConfigureAwait(false);

                    var rr = await tcs.Task.ConfigureAwait(false);
                    processedContentFallback = rr?.Content;
                }
                else
                {
                    var llmResult = await _clientAdapter.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
                    processedContentFallback = llmResult.Content;
                }

                if (string.IsNullOrWhiteSpace(processedContentFallback))
                {
                    _logger.LogWarning("ContextSynthesizer: ILLMClient returned empty content; no context will be injected.");
                    return string.Empty;
                }

                if (injectedTokenBudget.HasValue)
                {
                    var maxChars = injectedTokenBudget.Value * 4;
                    if (processedContentFallback.Length > maxChars)
                    {
                        processedContentFallback = processedContentFallback.Substring(0, Math.Max(0, maxChars));
                        _logger.LogInformation("ContextSynthesizer: truncated synthesized context to injected token budget ({Budget} tokens approx).", injectedTokenBudget.Value);
                    }
                }

                return processedContentFallback;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("ContextSynthesizer cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ContextSynthesizer: synthesis failed; returning concatenated context fallback.");
                return $"--- Retrieved Context ---\n{string.Join("\n---\n", normalized)}\n--- End Context ---";
            }
        }
    }
}