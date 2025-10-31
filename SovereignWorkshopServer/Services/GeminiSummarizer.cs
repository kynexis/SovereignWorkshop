using System.Text;
using System.Security.Cryptography;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Services.Adapters;

namespace SovereignWorkshopServer.Services;

public class GeminiSummarizer : ISummarizer
{
    private readonly IGeminiTokenCountingClient _geminiTokenCountingClient;
    private readonly GeminiClientAdapter _clientAdapter;
    private readonly ILogger<GeminiSummarizer> _logger;

    public GeminiSummarizer(IGeminiTokenCountingClient geminiTokenCountingClient, GeminiClientAdapter clientAdapter, ILogger<GeminiSummarizer> logger)
    {
        _geminiTokenCountingClient = geminiTokenCountingClient ?? throw new ArgumentNullException(nameof(geminiTokenCountingClient));
        _clientAdapter = clientAdapter ?? throw new ArgumentNullException(nameof(clientAdapter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        var contents = messages.Select(dto => new Content
        {
            Role = dto.SemanticRole?.Equals("user", StringComparison.OrdinalIgnoreCase) ?? false ? "user" : "model",
            Parts = dto.Contents?.Select(p => (IPart)new TextData { Text = p.Text }).ToList() ?? new List<IPart>()
        }).ToList();

        var request = new GenerateContentRequest { Contents = contents };

        try
        {
            return await _geminiTokenCountingClient.CountTokensAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Token counting failed in GeminiSummarizer; falling back to length heuristic.");
            var approx = string.Join("\n", messages.SelectMany(m => m.Contents.Select(c => c.Text)));
            return Math.Max(1, approx.Length / 4);
        }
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

        var request = new GenerateContentRequest
        {
            SystemInstruction = new Content { Parts = new List<IPart> { new TextData { Text = summarizationPrompt } } },
            Contents = new List<Content> { new Content { Role = "user", Parts = new List<IPart> { new TextData { Text = historyText } } } },
            GenerationConfig = new GenerationConfig
            {
                Temperature = 0.2f,
                TopP = 0.9f,
                Seed = seed
            }
        };

        try
        {
            var resp = await _clientAdapter.GetResponseAsync(request, null, cancellationToken).ConfigureAwait(false);
            var summary = resp.Text;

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
            _logger.LogError(ex, "Summarization request failed in GeminiSummarizer.");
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