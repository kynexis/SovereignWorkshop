using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Utils;

/// <summary>
/// Heuristic token estimation utilities. Extracted from ContextWeaver so it can be used on System A
/// for fast message selection without a round-trip to the LLM. Counts attachment parts as text placeholders.
/// </summary>
public static class TokenEstimator
{
    /// <summary>
    /// Estimate token count for arbitrary text using char/4 heuristic.
    /// </summary>
    public static int EstimateTextTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return Math.Max(1, text.Length / 4);
    }

    /// <summary>
    /// Estimate token count for a single ServerMessage using char/4 heuristic.
    /// Attachment-only parts are counted as placeholder text length.
    /// </summary>
    public static int EstimateMessageTokens(ServerMessage msg)
    {
        if (msg.Contents == null || !msg.Contents.Any()) return 0;

        int totalChars = 0;
        foreach (var part in msg.Contents)
        {
            if (!string.IsNullOrWhiteSpace(part.Text))
            {
                totalChars += part.Text.Length;
            }
            else if (!string.IsNullOrWhiteSpace(part.AttachmentId) || !string.IsNullOrWhiteSpace(part.DataUri) || !string.IsNullOrWhiteSpace(part.MediaType))
            {
                var placeholder = $"[attachment:{(part.AttachmentId ?? part.MediaType ?? "file")}]";
                totalChars += placeholder.Length;
            }
        }

        return Math.Max(1, totalChars / 4);
    }

    /// <summary>
    /// Estimate total token count for a list of ServerMessages.
    /// </summary>
    public static int EstimateTokens(IReadOnlyList<ServerMessage> messages)
    {
        if (messages == null || messages.Count == 0) return 0;
        return messages.Sum(msg => EstimateMessageTokens(msg));
    }

    /// <summary>
    /// Select the oldest N messages to archive so that the remaining conversation is approximately
    /// at or below targetRemainingTokens. Messages with DoNotSummarize = true are skipped.
    /// Returns an empty list if total tokens are already at or below the target.
    /// </summary>
    public static List<ServerMessage> SelectMessagesToRemove(
        IReadOnlyList<ServerMessage> messages,
        int targetRemainingTokens)
    {
        var toArchive = new List<ServerMessage>();
        var running = 0;

        for (int i = 0; i < messages.Count; i++)
        {
            var msg = messages[i];
            if (msg.DoNotSummarize) continue;

            int tokensForMsg = EstimateMessageTokens(msg);

            if (running + tokensForMsg > targetRemainingTokens && toArchive.Count > 0)
            {
                break;
            }

            running += tokensForMsg;
            toArchive.Add(msg);

            if (running >= targetRemainingTokens)
                break;
        }

        return toArchive;
    }
}
