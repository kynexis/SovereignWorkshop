using System.Text;
using System.Security.Cryptography;
using Mscc.GenerativeAI;
using SovereignWorkshop.Chat.Interfaces;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Requests;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Services;

/// <summary>
/// A vendor-agnostic summarizer that uses the generic ILLMClient to produce
/// summaries and an ITokenCountingClient for accurate token counts when available.
/// </summary>
public class GenericSummarizer : ISummarizer
{
    private readonly ITokenCountingClient? _tokenCountingClient;
    private readonly ILLMClient _llmClient;
    private readonly ILogger<GenericSummarizer> _logger;

    public GenericSummarizer(ITokenCountingClient? tokenCountingClient, ILLMClient llmClient, ILogger<GenericSummarizer> logger)
    {
        _tokenCountingClient = tokenCountingClient; // optional
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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
        _logger.LogDebug("GenericSummarizer: using heuristic token estimate = {Estimate}", approxTokens);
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

        int seed = ComputeDeterministicSeed(historyText);

        const string summarizationPrompt = """
            You are a historian that must produce a concise factual summary of the provided conversation fragments.
            Produce an informative, factual summary suitable for archival and later vector embedding.
            Do not critique, infer unstated facts, or introduce new information.
            Keep the summary focused on key facts, decisions, and entities.
            The summary should be in paragraph format, not bullet points.
            Output only the summary text.
            """;

        // Build a vendor-agnostic LLMRequest that contains the system instruction and history.
        var llmRequest = new LLMRequest();
        // System instruction as first message
        llmRequest.History.Add(new LLMMessage { Role = "system", Content = summarizationPrompt });
        // User message containing the history
        llmRequest.History.Add(new LLMMessage { Role = "user", Content = historyText });

        try
        {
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
            _logger.LogError(ex, "Summarization request failed in GenericSummarizer.");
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