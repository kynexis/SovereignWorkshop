using System.Security.Cryptography;
using System.Text;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Weaver.Api.Services;

public class WeaverSummarizer : ISummarizer
{
    private readonly ILLMClient _llmClient;
    private readonly ISlotQueueManager? _slotQueueManager;
    private readonly ILogger<WeaverSummarizer> _logger;
    private readonly AdapterMappingHelper.AdapterDefaults _adapterDefaults;
    private readonly string? _weaverPromptPath;
    private readonly string? _weaverGrammarPath;
    private string? _cachedPromptText;
    private string? _cachedGrammarText;

    public WeaverSummarizer(ILLMClient? llmClient, ISlotQueueManager? slotQueueManager, ILogger<WeaverSummarizer>? logger, IConfiguration? configuration)
    {
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        var configuration1 = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _slotQueueManager = slotQueueManager;
        
        _weaverPromptPath = configuration1.GetValue<string?>("Weaver:PromptPath");
        _weaverGrammarPath = configuration1.GetValue<string?>("Weaver:GrammarPath");

        var defaultTemp = configuration1.GetValue<float?>("Weaver:DefaultTemperature") ?? 0.6f;
        var defaultTopP = configuration1.GetValue<float?>("Weaver:DefaultTopP") ?? 0.85f;
        var defaultMaxTokens = configuration1.GetValue<int?>("Weaver:DefaultMaxTokens") ?? 10000;
        var defaultTopK = configuration1.GetValue<int?>("Weaver:DefaultTopK") ?? 20;
        _adapterDefaults = new AdapterMappingHelper.AdapterDefaults(defaultTemp, defaultTopP, defaultMaxTokens, defaultTopK);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage>? messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        var serverMessages = messages.ToList();
        if (serverMessages.Count == 0) return 0;

        // Try the generic LLM client first
        try
        {
            return await _llmClient.CountTokensForMessagesAsync(serverMessages, conversationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "LLM client token counting failed; using heuristic.");
        }

        // Fallback: TokenEstimator heuristic
        var estimate = TokenEstimator.EstimateTokens(serverMessages);
        _logger.LogDebug("WeaverSummarizer: using heuristic token estimate = {Estimate}", estimate);
        return estimate;
    }

    public async Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage>? batch,
        string? conversationId, bool skipSlotQueue = false, CancellationToken cancellationToken = default)
    {
        if (batch == null || batch.Count == 0) return (null, null);

        var meaningfulMessages = batch
            .Where(m => m.Contents.Any(p => !string.IsNullOrWhiteSpace(p.Text)))
            .ToList();

        var historyText = string.Join(
            Environment.NewLine + Environment.NewLine,
            meaningfulMessages.Select(m =>
                $"{m.SemanticRole}: {string.Join(" ", m.Contents.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t)))}")
        );

        if (string.IsNullOrWhiteSpace(historyText)) return (null, null);

        int seed = ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText);

        string systemPrompt;
        try
        {
            if (!string.IsNullOrWhiteSpace(_weaverPromptPath))
            {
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

            if (string.IsNullOrWhiteSpace(_cachedPromptText))
            {
                var baseDir = AppContext.BaseDirectory;
                var promptPathCandidate = Path.Combine(baseDir, "Docs", "WeaverPrompt.md");
                if (!File.Exists(promptPathCandidate))
                {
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

        systemPrompt += $"\n\n// DeterministicSeed: {seed}\n";

        var llmRequest = new LLMRequest();
        llmRequest.History.Add(new LLMMessage { Role = "system", Content = systemPrompt });
        llmRequest.History.Add(new LLMMessage { Role = "user", Content = historyText });

        var promptSettings = new PromptSettings
        {
            Temperature = 0.65f,
            TopP = 0.85f,
            MaxTokens = 8000,
            TopK = 20,
            Stream = false,
            Seed = Math.Abs(ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText)),
            NumPredict = 8000,
            PresencePenalty = 1.5f,
            FrequencyPenalty = 1f,
            Thinking = false,
            SlotId = 0,
            CachePrompt = false,
        };
        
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

        llmRequest.ModelSettings = new ModelSettings
        {
            Prompt = promptSettings
        };

        try
        {
            string? summary = null;
            if (skipSlotQueue || _slotQueueManager == null)
            {
                var resp = await _llmClient.GetResponseAsync(llmRequest, cancellationToken).ConfigureAwait(false);
                summary = resp?.Content;
            }
            else
            {
                var tcs = new TaskCompletionSource<LLMResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
                _logger.LogDebug("WeaverSummarizer: enqueuing LLM request to slot {Slot} (seed={Seed})", 1,
                    promptSettings.Seed);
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
                        tcs.TrySetException(exInner);
                    }
                }, SlotQueuePriority.Normal, cancellationToken).ConfigureAwait(false);

                var llmResp = await tcs.Task.ConfigureAwait(false);
                summary = llmResp?.Content;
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
