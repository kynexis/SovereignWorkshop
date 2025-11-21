using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Mscc.GenerativeAI;
using SovereignWorkshop.Chat.Interfaces;
using SovereignWorkshop.Chat.Utils;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Chat.Services;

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
    private readonly ILogger<WeaverSummarizer> _logger;
    private readonly IConfiguration _configuration;
    private readonly AdapterMappingHelper.AdapterDefaults _adapterDefaults;

    public WeaverSummarizer(ITokenCountingClient? tokenCountingClient, ILLMClient llmClient, ILogger<WeaverSummarizer> logger, IConfiguration configuration)
    {
        _tokenCountingClient = tokenCountingClient; // optional
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

        // Read adapter defaults from config or use reasonable defaults
        var defaultTemp = _configuration.GetValue<float?>("Weaver:DefaultTemperature") ?? 0.0f;
        var defaultTopP = _configuration.GetValue<float?>("Weaver:DefaultTopP") ?? 0.9f;
        var defaultMaxTokens = _configuration.GetValue<int?>("Weaver:DefaultMaxTokens") ?? 32000;
        var defaultTopK = _configuration.GetValue<int?>("Weaver:DefaultTopK") ?? 20;
        _adapterDefaults = new AdapterMappingHelper.AdapterDefaults(defaultTemp, defaultTopP, defaultMaxTokens, defaultTopK);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        // 1) If a vendor-specific token counter is available, prefer it for accuracy.
        if (_tokenCountingClient != null)
        {
            try
            {
                var contents = messages.Select(dto =>
                {
                    var parts = new List<IPart>();
                    if (dto.Contents != null)
                    {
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
            return await _llmClient.CountTokensForMessagesAsync(messages, conversationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "LLM client token counting failed; using heuristic.");
        }

        // 3) Heuristic fallback: approximate tokens by characters / 4
        var approx = string.Join("\n", messages.SelectMany(m => m.Contents.Select(c => c.Text ?? string.Empty)));
        var approxTokens = Math.Max(1, approx.Length / 4);
        _logger.LogDebug("WeaverSummarizer: using heuristic token estimate = {Estimate}", approxTokens);
        return approxTokens;
    }

    public async Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage> batch, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (batch == null || batch.Count == 0) return (null, null);

        var historyText = string.Join(
            Environment.NewLine + Environment.NewLine,
            batch.Select(m => $"{m.SemanticRole}: {string.Join(" ", m.Contents?.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t)) ?? Array.Empty<string>())}")
        );

        if (string.IsNullOrWhiteSpace(historyText)) return (null, null);

        // Compute deterministic seed from content + conversationId (if provided) to allow repeatable summarization given same inputs.
        int seed = ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText);

        // Prefer an editable prompt file in the app's Docs folder, fallback to embedded inline prompt.
        string systemPrompt;
        try
        {
            var baseDir = AppContext.BaseDirectory ?? Directory.GetCurrentDirectory();
            var promptPath = Path.Combine(baseDir, "Docs", "WeaverPrompt.md");
            if (!File.Exists(promptPath))
            {
                // Fallback: look relative to content root as well
                promptPath = Path.Combine(Directory.GetCurrentDirectory(), "Docs", "WeaverPrompt.md");
            }

            if (File.Exists(promptPath))
            {
                systemPrompt = await File.ReadAllTextAsync(promptPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Inline fallback (keeps previous summarizer behaviour)
                systemPrompt = """
                    You are The Weaver, the Royal Historian of the Sovereign Workshop.
                    Your directive is to ingest raw conversation logs and transmute them into the "Genesis Memory Structure."
                    Produce strictly structured Book/Part/Section JSON following the documented hierarchy. Output only valid JSON.
                    """;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read WeaverPrompt.md; using inline fallback prompt.");
            systemPrompt = "You are The Weaver, the Royal Historian. Produce a concise factual summary in JSON.";
        }

        // Append a deterministic seed instruction (this is a soft instruction for determinism)
        systemPrompt += $"\n\n// DeterministicSeed: {seed}\n";

        // Resolve model settings using AdapterMappingHelper defaults so we can set temperature/topP/topK/stream
        // Build a minimal ModelSettings object to pass into the ILLM client if supported by adapter
        var (temperature, topP, maxTokens, topK, stream, configuredSeed, numPredict) =
            AdapterMappingHelper.MapCorePromptSettings(
                modelSettings: null,
                logger: _logger,
                defaults: _adapterDefaults,
                openAiPicker: _ => null);

        // Force stream = false for deterministic summarization (we want single-body responses)
        stream = false;

        // Build LLMRequest using the system prompt + the history text as user content
        var llmRequest = new LLMRequest();
        llmRequest.History.Add(new LLMMessage { Role = "system", Content = systemPrompt });
        llmRequest.History.Add(new LLMMessage { Role = "user", Content = historyText });

        // Plug resolved prompt settings into the request ModelSettings so adapters may honor them
        llmRequest.ModelSettings = new ModelSettings
        {
            Prompt = new PromptSettings
            {
                Temperature = temperature,
                TopP = topP,
                MaxTokens = maxTokens,
                TopK = topK,
                Stream = stream,
                // Prefer provider-level configured seed if present; otherwise use deterministic seed derived from content
                Seed = configuredSeed ??
                       Math.Abs(ComputeDeterministicSeed((conversationId ?? string.Empty) + "|" + historyText)),
                NumPredict = numPredict ?? maxTokens
            }
        };

        try
        {
            // Call through to the configured ILLMClient. Many adapters will respect ModelSettings.Prompt values.
            var resp = await _llmClient.GetResponseAsync(llmRequest, cancellationToken).ConfigureAwait(false);
            var summary = resp.Content;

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