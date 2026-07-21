using System.Text;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Server.Services.Agentic;

public sealed class LLMContextCompactor : IContextCompactor
{
    readonly ILLMClient _llmClient;
    readonly ILogger<LLMContextCompactor> _logger;
    readonly string _promptsDirectory;

    public LLMContextCompactor(
        ILLMClient llmClient,
        ILogger<LLMContextCompactor> logger)
    {
        _llmClient = llmClient;
        _logger = logger;
        _promptsDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Prompts");
    }

    public async Task<ContextCompactionResult> CompactAsync(
        List<LLMMessage> history,
        int targetTokenBudget,
        CancellationToken ct)
    {
        var promptText = LoadCompactionPrompt();
        var (messagesToCompact, compactedIndices) = SelectMessagesToCompact(history);

        if (messagesToCompact.Count == 0)
        {
            return new ContextCompactionResult(string.Empty, new List<int>());
        }

        var conversationText = BuildConversationText(messagesToCompact);
        var summary = await GenerateSummaryAsync(promptText, conversationText, ct);

        _logger.LogInformation(
            "LLMContextCompactor: compacted {Count} messages (chars: {Chars}) into summary ({SummaryChars} chars).",
            messagesToCompact.Count,
            conversationText.Length,
            summary.Length);

        return new ContextCompactionResult(summary, compactedIndices);
    }

    (List<LLMMessage> messages, List<int> indices) SelectMessagesToCompact(List<LLMMessage> history)
    {
        var messages = new List<LLMMessage>();
        var indices = new List<int>();

        for (int i = 0; i < history.Count; i++)
        {
            var msg = history[i];
            if (msg.Role == "system") continue;

            var content = msg.Content?.ToString() ?? string.Empty;
            if (content.Contains("DoNotSummarize", StringComparison.OrdinalIgnoreCase)) continue;

            messages.Add(msg);
            indices.Add(i);
        }

        return (messages, indices);
    }

    string BuildConversationText(List<LLMMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var msg in messages)
        {
            var role = msg.Role switch
            {
                "assistant" => "Assistant",
                "user" => "User",
                "tool" => "Tool",
                _ => msg.Role
            };
            var content = msg.Content?.ToString() ?? string.Empty;
            sb.AppendLine($"[{role}]: {content}");
        }
        return sb.ToString().Trim();
    }

    async Task<string> GenerateSummaryAsync(string systemPrompt, string conversationText, CancellationToken ct)
    {
        var request = new LLMRequest
        {
            History = new List<LLMMessage>
            {
                new() { Role = "system", Content = systemPrompt },
                new() { Role = "user", Content = conversationText }
            }
        };

        var response = await _llmClient.GetResponseAsync(request, ct).ConfigureAwait(false);
        return response.Content?.ToString()?.Trim() ?? string.Empty;
    }

    string LoadCompactionPrompt()
    {
        try
        {
            var path = Path.Combine(_promptsDirectory, "Summary.md");
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load Summary.md prompt.");
        }

        return "Summarize the following conversation, preserving key facts, decisions, and technical details.";
    }
}
