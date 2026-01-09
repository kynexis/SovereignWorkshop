using System.Security.Cryptography;
using System.Text;
using Mscc.GenerativeAI;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Weaver.Api.Services;

/// <summary>
/// A vendor-agnostic summarizer that uses the generic ILLMClient to produce
/// summaries and an ITokenCountingClient for accurate token counts when available.
/// This WeaverSummarizer is tuned to use the editable Docs/WeaverPrompt.md as the system
/// instruction and to honor configurable/default model settings for deterministic output.
/// </summary>
public class WeaverSummarizer : ISummarizer
{
    private readonly ITokenCountingClient? _tokenCountingClient;
    private readonly ILLMClient _llmClient;
    private readonly ISlotQueueManager? _slotQueueManager;
    private readonly ILogger<WeaverSummarizer> _logger;
    private readonly AdapterMappingHelper.AdapterDefaults _adapterDefaults;
    private readonly string? _weaverPromptPath;
    private readonly string? _weaverGrammarPath;
    private string? _cachedPromptText;
    private string? _cachedGrammarText;

    public WeaverSummarizer(ITokenCountingClient? tokenCountingClient, ILLMClient? llmClient, ISlotQueueManager? slotQueueManager, ILogger<WeaverSummarizer>? logger, IConfiguration? configuration)
    {
        _tokenCountingClient = tokenCountingClient; // optional
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        var configuration1 = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _slotQueueManager = slotQueueManager;
        
        _weaverPromptPath = configuration1.GetValue<string?>("Weaver:PromptPath");
        _weaverGrammarPath = configuration1.GetValue<string?>("Weaver:GrammarPath");

        // Read adapter defaults from config or use reasonable defaults
        var defaultTemp = configuration1.GetValue<float?>("Weaver:DefaultTemperature") ?? 0.5f;
        var defaultTopP = configuration1.GetValue<float?>("Weaver:DefaultTopP") ?? 0.95f;
        var defaultMaxTokens = configuration1.GetValue<int?>("Weaver:DefaultMaxTokens") ?? 10000;
        var defaultTopK = configuration1.GetValue<int?>("Weaver:DefaultTopK") ?? 20;
        _adapterDefaults = new AdapterMappingHelper.AdapterDefaults(defaultTemp, defaultTopP, defaultMaxTokens, defaultTopK);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage>? messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        // 1) If a vendor-specific token counter is available, prefer it for accuracy.
        var serverMessages = messages.ToList();
        if (_tokenCountingClient != null)
        {
            try
            {
                var contents = serverMessages.Select(dto =>
                {
                    var parts = new List<IPart>();
                    foreach (var p in dto.Contents)
                    {
                        if (!string.IsNullOrWhiteSpace(p.Text))
                        {
                            parts.Add(new TextData { Text = p.Text });
                        }
                        else if (!string.IsNullOrWhiteSpace(p.AttachmentId) || !string.IsNullOrWhiteSpace(p.DataUri) || !string.IsNullOrWhiteSpace(p.MediaType))
                        {
                            var placeholder = $"[attachment:{(p.AttachmentId ?? p.MediaType ?? "file")}]";
                            parts.Add(new TextData { Text = placeholder });
                        }
                    }
                    if (parts.Count == 0) parts.Add(new TextData { Text = string.Empty });

                    return new Content
                    {
                        Role = dto.SemanticRole?.Equals("user", StringComparison.OrdinalIgnoreCase) ?? false ? "user" : "model",
                        Parts = parts
                    };
                }).ToList();

                var request = new GenerateContentRequest { Contents = contents };

                return await _tokenCountingClient.CountTokensAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Preferred vendor token counting failed; falling back.");
            }
        }

        // 2) Ask the generic LLM client if it can provide a count (adapters may implement heuristic)
        try
        {
            return await _llmClient.CountTokensForMessagesAsync(serverMessages, conversationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "LLM client token counting failed; using heuristic.");
        }

        // 3) Heuristic fallback: approximate tokens by characters / 4
        var approx = string.Join("\n", serverMessages.SelectMany(m => m.Contents.Select(c => c.Text ?? string.Empty)));
        var approxTokens = Math.Max(1, approx.Length / 4);
        _logger.LogDebug("WeaverSummarizer: using heuristic token estimate = {Estimate}", approxTokens);
        return approxTokens;
    }

    public async Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage>? batch,
        string? conversationId, CancellationToken cancellationToken = default)
    {
        if (batch == null || batch.Count == 0) return (null, null);

        // Only include messages that have at least one non-empty text part. Messages composed solely of attachments
        // or empty text should be ignored for summarization.
        var meaningfulMessages = batch
            .Where(m => m.Contents.Any(p => !string.IsNullOrWhiteSpace(p.Text)))
            .ToList();

        var historyText = string.Join(
            Environment.NewLine + Environment.NewLine,
            meaningfulMessages.Select(m =>
                $"{m.SemanticRole}: {string.Join(" ", m.Contents.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t)))}")
        );

        if (string.IsNullOrWhiteSpace(historyText)) return (null, null);

        // Compute deterministic seed from content + conversationId (if provided) to allow repeatable summarization given same inputs.
        int seed = ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText);

        // Prefer explicit configured prompt path, then fallback to distribution Docs, then inline fallback.
        string systemPrompt;
        try
        {
            if (!string.IsNullOrWhiteSpace(_weaverPromptPath))
            {
                // Use configured absolute/relative path (preferred)
                if (_cachedPromptText == null)
                {
                    if (File.Exists(_weaverPromptPath))
                    {
                        _cachedPromptText = await File.ReadAllTextAsync(_weaverPromptPath, cancellationToken).ConfigureAwait(false);
                        _logger.LogDebug("WeaverSummarizer: loaded prompt from configured Weaver:PromptPath = {Path}", _weaverPromptPath);
                    }
                    else
                    {
                        _logger.LogWarning("WeaverSummarizer: configured Weaver:PromptPath does not exist: {Path}", _weaverPromptPath);
                    }
                }
            }

            // If not loaded yet, try app base Docs location (useful when running from build/output)
            if (string.IsNullOrWhiteSpace(_cachedPromptText))
            {
                var baseDir = AppContext.BaseDirectory;
                var promptPathCandidate = Path.Combine(baseDir, "Docs", "WeaverPrompt.md");
                if (!File.Exists(promptPathCandidate))
                {
                    // also try solution/workdir Docs folder as fallback
                    promptPathCandidate = Path.Combine(Directory.GetCurrentDirectory(), "Docs", "WeaverPrompt.md");
                }

                if (File.Exists(promptPathCandidate))
                {
                    try
                    {
                        _cachedPromptText = await File.ReadAllTextAsync(promptPathCandidate, cancellationToken).ConfigureAwait(false);
                        _logger.LogDebug("WeaverSummarizer: loaded prompt from {Path}", promptPathCandidate);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "WeaverSummarizer: failed to read prompt from {Path}", promptPathCandidate);
                    }
                }
                else
                {
                    _logger.LogDebug("WeaverSummarizer: no prompt file found at AppBase or working Docs locations.");
                }
            }

            // Use cached prompt if available, otherwise inline fallback
            if (!string.IsNullOrWhiteSpace(_cachedPromptText))
            {
                systemPrompt = _cachedPromptText;
            }
            else
            {
                systemPrompt = """
                    You are The Weaver, the Royal Historian of the Sovereign Workshop.
                    Your directive is to ingest raw conversation logs and transmute them into the "Genesis Memory Structure."
                    Produce strictly structured Book/Part/Section JSON following the documented hierarchy. Output only valid JSON.
                    """;
                _logger.LogInformation("WeaverSummarizer: using inline fallback prompt.");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WeaverSummarizer: unexpected error while loading prompt; using inline fallback.");
            systemPrompt = "You are The Weaver, the Royal Historian. Produce a concise factual summary in JSON.";
        }

        // Append a deterministic seed instruction (this is a soft instruction for determinism)
        systemPrompt += $"\n\n// DeterministicSeed: {seed}\n";

        // Resolve model settings using AdapterMappingHelper defaults so we can set temperature/topP/topK/stream
        // Build a minimal ModelSettings object to pass into the ILLM client if supported by adapter
        var (temperature, topP, maxTokens, topK, _, configuredSeed, numPredict) =
            AdapterMappingHelper.MapCorePromptSettings(
                modelSettings: null,
                logger: _logger,
                defaults: _adapterDefaults,
                openAiPicker: _ => null);

        // Build LLMRequest using the system prompt + the history text as user content
        var llmRequest = new LLMRequest();
        llmRequest.History.Add(new LLMMessage { Role = "system", Content = systemPrompt });
        llmRequest.History.Add(new LLMMessage { Role = "user", Content = historyText });

        // Resolve model settings using AdapterMappingHelper (already computed earlier)
        var promptSettings = new PromptSettings
        {
            Temperature = temperature,
            TopP = topP,
            MaxTokens = maxTokens,
            TopK = topK,
            Stream = false, // We want a single response
            Seed = configuredSeed ??
                   Math.Abs(ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText)),
            NumPredict = numPredict ?? maxTokens,
            FrequencyPenalty = 1.3f,
            Thinking = true,
            SlotId = 1, // Weaver uses slot 1 for the summary
            CachePrompt = false // Weaver doesn't need to cache the prompt
        };
        
        // Merge grammar from configuration (lazy-read & cache)
        if (!string.IsNullOrWhiteSpace(_weaverGrammarPath))
        {
            try
            {
                if (_cachedGrammarText == null)
                {
                    _cachedGrammarText = await File.ReadAllTextAsync(_weaverGrammarPath, cancellationToken)
                        .ConfigureAwait(false);
                }
        
                if (!string.IsNullOrWhiteSpace(_cachedGrammarText))
                {
                    promptSettings = promptSettings with { Grammar = _cachedGrammarText };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "WeaverSummarizer: failed to read grammar at {Path}", _weaverGrammarPath);
            }
        }

        // Assign ModelSettings once, using the promptSettings we built/merged above
        llmRequest.ModelSettings = new ModelSettings
        {
            Prompt = promptSettings
        };

        try
        {
            // If a SlotQueueManager is available, enqueue the LLM call into slot 1 and await the result.
            string? summary = null;
            if (_slotQueueManager != null)
            {
                var tcs = new TaskCompletionSource<LLMResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
                _logger.LogDebug("WeaverSummarizer: enqueuing LLM request to slot {Slot} (seed={Seed})", 1, promptSettings.Seed);
                await _slotQueueManager.EnqueueScopedAsync(1, async (sp, ctScoped) =>
                {
                    try
                    {
                        _logger.LogDebug("WeaverSummarizer: slot worker invoked for seed={Seed}", promptSettings.Seed);
                        var resp = await _llmClient.GetResponseAsync(llmRequest, ctScoped).ConfigureAwait(false);
                        tcs.TrySetResult(resp);
                    }
                    catch (Exception exInner)
                    {
                        _logger.LogError(exInner, "WeaverSummarizer: exception from _llmClient.GetResponseAsync in slot worker");
                        tcs.TrySetException(exInner);
                    }
                }, SlotQueuePriority.Normal, cancellationToken).ConfigureAwait(false);

                LLMResponse? llmResp = null;
                try
                {
                    llmResp = await tcs.Task.ConfigureAwait(false);
                    _logger.LogDebug("WeaverSummarizer: received LLM response (len={Len})", llmResp?.Content?.Length ?? 0);
                }
                catch (Exception exTcs)
                {
                    _logger.LogError(exTcs, "WeaverSummarizer: tcs.Task faulted after slot execution");
                    throw;
                }

                summary = llmResp?.Content;
            }
            else
            {
                // No slot manager available - fallback to direct call
                var resp = await _llmClient.GetResponseAsync(llmRequest, cancellationToken).ConfigureAwait(false);
                summary = resp.Content;
            }
            int? tokenCount = null;
            try
            {
                tokenCount = await CountTokensForMessagesAsync(batch, conversationId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exCount)
            {
                _logger.LogDebug(exCount, "Token counting for archived batch failed.");
            }

            return (summary, tokenCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Summarization request failed in WeaverSummarizer.");
            return (null, null);
        }
    }

    private static int ComputeDeterministicSeed(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = SHA256.HashData(bytes);
        return BitConverter.ToInt32(hash, 0);
    }
}