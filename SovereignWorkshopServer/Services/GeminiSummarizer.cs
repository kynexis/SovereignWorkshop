using System.Security.Cryptography;
using System.Text;
using SovereignWorkshopServer.Interfaces.Gemini;
using SovereignWorkshopServer.Models;
using MEA = Microsoft.Extensions.AI;

namespace SovereignWorkshopServer.Services;

/// <summary>
/// Server-side ISummarizer implementation that delegates to SovereignGeminiClient (registered as MEA.IChatClient / ITokenCountingChatClient).
/// Converts GhostChatMessageDto -> MEA.ChatMessage and uses the client for token counting and summarization.
/// Produces a deterministic seed derived from batch contents and passes it to the chat options.
/// </summary>
public class GeminiSummarizer : ISummarizer
{
    private readonly ITokenCountingChatClient _tokenCountingClient;
    private readonly MEA.IChatClient _chatClient;
    private readonly ILogger<GeminiSummarizer> _logger;

    public GeminiSummarizer(ITokenCountingChatClient tokenCountingClient, MEA.IChatClient chatClient, ILogger<GeminiSummarizer> logger)
    {
        _tokenCountingClient = tokenCountingClient ?? throw new ArgumentNullException(nameof(tokenCountingClient));
        _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<GhostChatMessageDto> messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        var chatMessages = messages.Select(dto => ToChatMessage(dto)).ToList();
        try
        {
            var opts = new MEA.ChatOptions { ConversationId = conversationId ?? string.Empty };
            var count = await _tokenCountingClient.CountTokensForMessagesAsync(chatMessages, opts, cancellationToken).ConfigureAwait(false);
            return count;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Token counting failed in GeminiSummarizer; falling back to length heuristic.");
            var approx = chatMessages.Select(cm => string.Join("\n", cm.Contents.OfType<MEA.TextContent>().Select(t => t.Text ?? string.Empty)))
                                     .Aggregate(string.Empty, (a, b) => a + "\n" + b);
            return Math.Max(1, approx.Length / 4);
        }
    }

    public async Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<GhostChatMessageDto> batch, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (batch == null || batch.Count == 0) return (null, null);

        // Build history text
        var historyText = string.Join(
            Environment.NewLine + Environment.NewLine,
            batch.Select(m => $"{m.SemanticRole}: {string.Join(" ", m.Contents?.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t)) ?? Array.Empty<string>())}")
        );

        if (string.IsNullOrWhiteSpace(historyText)) return (null, null);

        // Compute deterministic seed (SHA256 -> 32-bit int)
        int seed = ComputeDeterministicSeed(historyText);

        const string summarizationPrompt = """
            You are a historian that must produce a concise factual summary of the provided conversation fragments.
            Produce an informative, factual summary suitable for archival and later vector embedding.
            Do not critique, infer unstated facts, or introduce new information.
            Keep the summary focused on key facts, decisions, and entities.
            The summary should be in paragraph format, not bullet points.
            Output only the summary text.
            """;

        var chatMessages = new List<MEA.ChatMessage>
        {
            new(MEA.ChatRole.System, new List<MEA.AIContent>{ new MEA.TextContent(summarizationPrompt) }),
            new(MEA.ChatRole.User, new List<MEA.AIContent>{ new MEA.TextContent(historyText) })
        };

        var options = new MEA.ChatOptions
        {
            ConversationId = conversationId ?? string.Empty,
            Temperature = 0.2f,   // low temperature for determinism
            TopP = 0.9f,
            Seed = seed
        };

        try
        {
            var resp = await _chatClient.GetResponseAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);
            var responseMessage = resp.Messages.FirstOrDefault();
            var textParts = responseMessage?.Contents.OfType<MEA.TextContent>().Select(tc => tc.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            var summary = textParts != null && textParts.Any() ? string.Join("\n", textParts).Trim() : null;

            int? tokenCount = null;
            try
            {
                var count = await CountTokensForMessagesAsync(batch, conversationId, cancellationToken).ConfigureAwait(false);
                tokenCount = count;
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

    private static MEA.ChatMessage ToChatMessage(GhostChatMessageDto dto)
    {
        var parts = new List<MEA.AIContent>();
        if (dto.Contents != null)
        {
            foreach (var p in dto.Contents)
            {
                if (!string.IsNullOrWhiteSpace(p.Text))
                    parts.Add(new MEA.TextContent(p.Text));
            }
        }

        var role = dto.SemanticRole?.Equals("user", StringComparison.OrdinalIgnoreCase) ?? false ? MEA.ChatRole.User : MEA.ChatRole.Assistant;
        return new MEA.ChatMessage(role, parts);
    }

    private static int ComputeDeterministicSeed(string text)
    {
        // SHA256 then take first 4 bytes as int (deterministic)
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = SHA256.HashData(bytes);
        // take first 4 bytes little-endian
        int seed = BitConverter.ToInt32(hash, 0);
        return seed;
    }
}