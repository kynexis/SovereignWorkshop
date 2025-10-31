using System.Linq;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Models.Domain;

namespace SovereignWorkshopServer.Utils.Converters;

/// <summary>
/// Converts Gemini / Mscc.GenerativeAI responses into the project's vendor-neutral types.
/// </summary>
public static class GeminiResponseConverter
{
    /// <summary>
    /// Convert a vendor GenerateContentResponse into a generic LLMResponse.
    /// Picks the first candidate and the most appropriate text content.
    /// </summary>
    public static LLMResponse ToLLMResponse(GenerateContentResponse? vendorResponse)
    {
        if (vendorResponse == null)
            return new LLMResponse { Content = string.Empty };

        var candidate = vendorResponse.Candidates?.FirstOrDefault();
        if (candidate?.Content == null)
            return new LLMResponse { Content = string.Empty };

        string contentText = string.Empty;

        // Prefer the simple Text field on Part (public). Concatenate all parts' Text if necessary.
        var parts = candidate.Content.Parts;
        if (parts != null && parts.Count > 0)
        {
            // If the first part has a Text value, use that as the primary content.
            if (!string.IsNullOrEmpty(parts[0].Text))
            {
                contentText = parts[0].Text;
            }
            else
            {
                // Fallback: join any non-empty Text from all parts.
                var sb = new System.Text.StringBuilder();
                foreach (var part in parts)
                {
                    if (!string.IsNullOrEmpty(part.Text))
                    {
                        sb.Append(part.Text);
                    }
                }
                contentText = sb.ToString();
            }
        }

        return new LLMResponse { Content = contentText ?? string.Empty };
    }

    /// <summary>
    /// Convert a vendor GenerateContentResponse into a ServerMessage (assistant message).
    /// This is a convenience for adapters that want to persist/broadcast the assistant result.
    /// </summary>
    public static ServerMessage ToAssistantServerMessage(GenerateContentResponse? vendorResponse, Guid sessionId, string? ghostIdentity = null, string? clientMessageId = null)
    {
        var contentText = ToLLMResponse(vendorResponse).Content ?? string.Empty;
        return new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            SemanticRole = "Assistant",
            Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart(contentText) },
            GhostIdentity = ghostIdentity,
            ClientMessageId = clientMessageId,
            CreatedUtc = DateTime.UtcNow
        };
    }
}