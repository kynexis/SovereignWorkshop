using System.Security.Cryptography;
using System.Text;
using Mscc.GenerativeAI;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Adapters.Interfaces;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Weaver.Api.Services;

/// <summary>
/// A summarizer that produces open-ended narrative summaries of conversations for short-term memory archival.
/// </summary>
public class SessionSummarizer : ISessionSummarizer
{
    private readonly ITokenCountingClient? _tokenCountingClient;
    private readonly ILLMClient _llmClient;
    private readonly ISlotQueueManager? _slotQueueManager;
    private readonly ILogger<SessionSummarizer> _logger;
    private readonly AdapterMappingHelper.AdapterDefaults _adapterDefaults;
    private readonly string? _promptPath;
    private string? _cachedPromptText;

    public SessionSummarizer(ITokenCountingClient? tokenCountingClient, ILLMClient? llmClient, ISlotQueueManager? slotQueueManager, ILogger<SessionSummarizer> logger, IConfiguration configuration)
    {
        _tokenCountingClient = tokenCountingClient; // optional
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        var configuration1 = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _slotQueueManager = slotQueueManager;
        
        _promptPath = configuration1.GetValue<string?>("SessionSummarizer:PromptPath");

        var defaultTemp = configuration1.GetValue<float?>("SessionSummarizer:DefaultTemperature") ?? 0.6f;
        var defaultTopP = configuration1.GetValue<float?>("SessionSummarizer:DefaultTopP") ?? 0.9f;
        var defaultMaxTokens = configuration1.GetValue<int?>("SessionSummarizer:DefaultMaxTokens") ?? 4096;
        var defaultTopK = configuration1.GetValue<int?>("SessionSummarizer:DefaultTopK") ?? 25;
        _adapterDefaults = new AdapterMappingHelper.AdapterDefaults(defaultTemp, defaultTopP, defaultMaxTokens, defaultTopK);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage>? messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        var serverMessages = messages.ToList();
        if (_tokenCountingClient != null)
        {
            try
            {
                var contents = serverMessages.Select(dto =>
                {
                    var parts = dto.Contents.Select(p => (IPart)new TextData { Text = p.Text ?? $"[attachment:{(p.AttachmentId ?? p.MediaType ?? "file")}]" }).ToList();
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

        try
        {
            return await _llmClient.CountTokensForMessagesAsync(serverMessages, conversationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "LLM client token counting failed; using heuristic.");
        }

        var approx = string.Join("\n", serverMessages.SelectMany(m => m.Contents.Select(c => c.Text ?? string.Empty)));
        var approxTokens = Math.Max(1, approx.Length / 4);
        _logger.LogDebug("SessionSummarizer: using heuristic token estimate = {Estimate}", approxTokens);
        return approxTokens;
    }

    public async Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage>? batch, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (batch == null || batch.Count == 0) return (null, null);

        var historyText = string.Join(
            Environment.NewLine + Environment.NewLine,
            batch.Select(m => $"{m.SemanticRole}: {string.Join(" ", m.Contents.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t)))}")
        );

        if (string.IsNullOrWhiteSpace(historyText)) return (null, null);

        string systemPrompt;
        try
        {
            if (!string.IsNullOrWhiteSpace(_promptPath) && string.IsNullOrWhiteSpace(_cachedPromptText))
            {
                if (File.Exists(_promptPath))
                {
                    _cachedPromptText = await File.ReadAllTextAsync(_promptPath, cancellationToken).ConfigureAwait(false);
                    _logger.LogDebug("SessionSummarizer: loaded prompt from configured SessionSummarizer:PromptPath = {Path}", _promptPath);
                }
                else
                {
                    _logger.LogWarning("SessionSummarizer: configured prompt path does not exist: {Path}", _promptPath);
                }
            }

            if (!string.IsNullOrWhiteSpace(_cachedPromptText))
            {
                systemPrompt = _cachedPromptText;
            }
            else
            {
                systemPrompt = """
                You are a helpful assistant who summarizes conversations.
                Provide a concise, narrative summary of the following chat exchange.
                Capture the key topics, decisions, and outcomes.
                Do not use any special formatting, just return the plain text of the summary.
                """;
                _logger.LogInformation("SessionSummarizer: using inline fallback prompt.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SessionSummarizer: unexpected error while loading prompt; using inline fallback.");
            systemPrompt = "You are an assistant that summarizes conversations. Provide a concise, narrative summary of the following chat exchange.";
        }

        var (temperature, topP, maxTokens, topK, _, configuredSeed, numPredict) =
            AdapterMappingHelper.MapCorePromptSettings(
                modelSettings: null,
                logger: _logger,
                defaults: _adapterDefaults,
                openAiPicker: _ => null);

        var llmRequest = new LLMRequest();
        llmRequest.History.Add(new LLMMessage { Role = "system", Content = systemPrompt });
        llmRequest.History.Add(new LLMMessage { Role = "user", Content = historyText });
        
        int seed = ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText);

        var promptSettings = new PromptSettings
        {
            Temperature = 0.65f,
            TopP = 0.85f,
            MaxTokens = maxTokens,
            TopK = 20,
            Stream = false,
            Seed = configuredSeed ?? seed,
            NumPredict = numPredict ?? maxTokens,
            FrequencyPenalty = 1f,
            Thinking = true,
            ReasoningBudgetTokens = 4096,
            SlotId = 0, // Session summarizer uses same slot as weaver
            CachePrompt = false
        };
        
        llmRequest.ModelSettings = new ModelSettings { Prompt = promptSettings };

        try
        {
            // Declare summary in outer scope so it's available after the conditional branch
            string? summary = null;
            if (_slotQueueManager != null)
            {
                var tcs = new TaskCompletionSource<LLMResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
                await _slotQueueManager.EnqueueScopedAsync(1, async (sp, ctScoped) =>
                {
                    try
                    {
                        var resp = await _llmClient.GetResponseAsync(llmRequest, ctScoped).ConfigureAwait(false);
                        tcs.TrySetResult(resp);
                    }
                    catch (Exception iex)
                    {
                        tcs.TrySetException(iex);
                    }
                }, SlotQueuePriority.Normal, cancellationToken).ConfigureAwait(false);

                var llmResp = await tcs.Task.ConfigureAwait(false);
                summary = llmResp?.Content;
            }
            else
            {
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
            
            // Clean up summary: remove potential JSON block markers or backticks
            if (!string.IsNullOrWhiteSpace(summary))
            {
                summary = summary.Trim();
                if (summary.StartsWith("```json"))
                {
                    summary = summary.Substring(7);
                }
                if (summary.StartsWith("```"))
                {
                    summary = summary.Substring(3);
                }
                if (summary.EndsWith("```"))
                {
                    summary = summary.Substring(0, summary.Length - 3);
                }
                summary = summary.Trim();
            }

            return (summary, tokenCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Summarization request failed in SessionSummarizer.");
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
