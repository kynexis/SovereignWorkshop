using System;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Config;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Utils;

public static class LLMRequestBuilder
{
    private static readonly Regex Base64ImageRegex = new(
        @"data:image\/[a-zA-Z0-9.-]+;base64,[a-zA-Z0-9+\/=\s\r\n""']+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static LLMRequest BuildFromClientDto(
        ClientRequestDto incomingClient,
        IEnumerable<ServerMessage> sessionMessages,
        IEnumerable<string>? injectedContextChunks = null,
        string? toolsXml = null,
        string? agenticInstructions = null,
        ModelSettings? overrides = null,
        Dictionary<string, (string MediaType, string Base64)>? imageBase64Map = null,
        DateTime? now = null,
        IOptions<UserTimezoneSettings>? tzOptions = null)
    {
        var derivedSettings = overrides ?? BuildModelSettingsFromClientDto(incomingClient);

        var llm = new LLMRequest
        {
            ModelSettings = derivedSettings,
        };

        // 1) System prompt initialization — order: systemInstructions, toolsXml, agenticInstructions
        var unifiedSystemPrompt = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(incomingClient.systemInstructions))
            unifiedSystemPrompt.AppendLine(incomingClient.systemInstructions);

        if (!string.IsNullOrWhiteSpace(toolsXml))
            unifiedSystemPrompt.AppendLine(toolsXml);

        if (!string.IsNullOrWhiteSpace(agenticInstructions))
        {
            unifiedSystemPrompt.AppendLine("<agentic_instructions>");
            unifiedSystemPrompt.AppendLine(agenticInstructions);
            unifiedSystemPrompt.AppendLine("</agentic_instructions>");
        }

        if (unifiedSystemPrompt.Length > 0)
        {
            llm.History.Add(new LLMMessage
            {
                Role = "system",
                Content = unifiedSystemPrompt.ToString().Trim()
            });
        }

        // 2) Map remaining chat messages
        int? lastUserMessageIndex = null;

        foreach (var msg in sessionMessages.Where(m =>
                  {
                      if (m.IsArchived) return false;
                      var mapped = MessageMapper.ToLlmRole(m.SemanticRole);
                      return !string.Equals(mapped, "system", StringComparison.OrdinalIgnoreCase)
                            && m.IsForModel;
                  }))
        {
            var contentPartsList = new List<object>();
            bool hasImages = false;

            foreach (var c in msg.Contents)
            {
                var textPart = string.IsNullOrWhiteSpace(c.Text) ? null : c.Text.Trim();

                if (!string.IsNullOrWhiteSpace(c.AttachmentId) &&
                    imageBase64Map != null &&
                    imageBase64Map.TryGetValue(c.AttachmentId, out var imageData))
                {
                    if (imageData.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        hasImages = true;
                        contentPartsList.Add(new
                        {
                            type = "image_url",
                            image_url = new
                            {
                                url = $"data:{imageData.MediaType};base64,{imageData.Base64}"
                            }
                        });

                        if (!string.IsNullOrWhiteSpace(textPart))
                        {
                            contentPartsList.Add(new { type = "text", text = textPart });
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(c.AttachmentId))
                {
                    var name = !string.IsNullOrWhiteSpace(textPart) ? textPart : "Document";
                    var extLabel = $"[File Attachment: {name}]";
                    
                    if (!string.IsNullOrWhiteSpace(c.Description))
                    {
                        extLabel += $"\n\n--- Contents of {name} ---\n{c.Description}\n-----------------------------";
                    }

                    contentPartsList.Add(new { type = "text", text = extLabel });
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(textPart))
                    {
                        contentPartsList.Add(new { type = "text", text = textPart });
                    }
                    else if (!string.IsNullOrWhiteSpace(c.DataUri))
                    {
                        contentPartsList.Add(new { type = "text", text = $"[InlineAttachment: {c.MediaType ?? "unknown"}]" });
                    }
                }
            }

            // Determine final payload type based on whether the message has images
            object finalContent;
            if (hasImages)
            {
                finalContent = contentPartsList;
            }
            else
            {
                var rawJoinedText = string.Join("\n\n", contentPartsList
                    .Select(p => p.GetType().GetProperty("text")?.GetValue(p) as string)
                    .Where(s => !string.IsNullOrEmpty(s)));

                finalContent = Base64ImageRegex.Replace(rawJoinedText, "[REDACTED BASE64 IMAGE DATA]");
            }

            var mappedRole = MessageMapper.ToLlmRole(msg.SemanticRole);
            
            llm.History.Add(new LLMMessage
            {
                Role = mappedRole,
                Content = finalContent
            });

            if (string.Equals(mappedRole, "user", StringComparison.OrdinalIgnoreCase))
            {
                lastUserMessageIndex = llm.History.Count - 1;
            }
        }

        // 3) Inject telemetry + context header onto the last user message
        // Final structure: <environment_telemetry> + <retrieved_context> + [USER UTTERANCE START] + user text
        if (lastUserMessageIndex.HasValue)
        {
            var effectiveNow = ResolveEffectiveNow(now, tzOptions);
            var sessionMsgList = sessionMessages.ToList();
            var targetMessage = llm.History[lastUserMessageIndex.Value];
            var lastUserMsg = FindLastUserMessage(sessionMsgList);
            var lastAssistantBeforeUser = FindLastAssistantBeforeUser(sessionMsgList, lastUserMsg);
            var telemetryBlock = BuildEnvironmentTelemetryBlock(
                effectiveNow, lastUserMsg, sessionMsgList.Count, lastAssistantBeforeUser);

            var contextBlock = injectedContextChunks != null && injectedContextChunks.Any()
                ? BuildContextBlock(injectedContextChunks.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList())
                : null;

            var headerParts = new List<string> { telemetryBlock };
            if (contextBlock != null)
            {
                headerParts.Add(contextBlock);
            }
            headerParts.Add("[USER UTTERANCE START]");
            var header = string.Join("\n\n", headerParts);

            if (targetMessage.Content is string existingText)
            {
                targetMessage.Content = header + "\n\n" + existingText;
            }
            else if (targetMessage.Content is IList<object> contentParts)
            {
                contentParts.Insert(0, new { type = "text", text = header });
            }
        }

        return llm;
    }

    private static DateTimeOffset ResolveEffectiveNow(DateTime? now, IOptions<UserTimezoneSettings>? tzOptions)
    {
        if (now.HasValue)
            return new DateTimeOffset(now.Value);

        var utcNow = DateTimeOffset.UtcNow;

        // Try to resolve timezone from settings
        if (tzOptions?.Value?.IanaId != null)
        {
            try
            {
                var timeZone = TimeZoneInfo.FindSystemTimeZoneById(tzOptions.Value.IanaId);
                return TimeZoneInfo.ConvertTime(utcNow, timeZone);
            }
            catch (TimeZoneNotFoundException)
            {
                // Fall through to UTC
            }
            catch (InvalidTimeZoneException)
            {
                // Fall through to UTC
            }
        }

        return utcNow;
    }

    private static string BuildEnvironmentTelemetryBlock(
        DateTimeOffset now,
        ServerMessage lastUserMsg,
        int totalMessages,
        DateTime? lastAssistantTimestamp)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<environment_telemetry>");
        sb.AppendLine($"Current time: {now:yyyy-MM-ddTHH:mm:sszzz}");
        sb.AppendLine($"Time since last turn: {FormatElapsedTime(lastUserMsg.CreatedUtc, lastAssistantTimestamp, totalMessages)}");
        sb.AppendLine($"Session message count: {totalMessages}");
        sb.AppendLine("</environment_telemetry>");
        return sb.ToString().TrimEnd();
    }

    private static string FormatElapsedTime(
        DateTime userMessageTime,
        DateTime? lastAssistantTimestamp,
        int totalMessages)
    {
        if (!lastAssistantTimestamp.HasValue || totalMessages <= 1)
            return "Session start";

        var elapsed = userMessageTime - lastAssistantTimestamp.Value;
        if (elapsed.TotalMinutes < 1)
            return $"{(int)elapsed.TotalSeconds} seconds ago";

        var parts = new List<string>();
        if (elapsed.TotalHours >= 1)
            parts.Add($"{(int)elapsed.TotalHours} {((int)elapsed.TotalHours == 1 ? "hour" : "hours")}");
        var remainingMinutes = (int)elapsed.TotalMinutes % 60;
        if (remainingMinutes > 0)
            parts.Add($"{remainingMinutes} {(remainingMinutes == 1 ? "minute" : "minutes")}");
        else if (parts.Count == 0)
            parts.Add("0 minutes");

        return string.Join(" ", parts) + " ago";
    }

    private static ServerMessage FindLastUserMessage(IEnumerable<ServerMessage> messages)
    {
        ServerMessage? lastUser = null;
        foreach (var msg in messages)
        {
            if (!msg.IsArchived && msg.IsForModel)
            {
                var mapped = MessageMapper.ToLlmRole(msg.SemanticRole);
                if (string.Equals(mapped, "user", StringComparison.OrdinalIgnoreCase))
                    lastUser = msg;
            }
        }
        return lastUser!;
    }

    private static DateTime? FindLastAssistantBeforeUser(
        IEnumerable<ServerMessage> messages,
        ServerMessage lastUserMsg)
    {
        bool pastUser = false;
        DateTime? lastAssistant = null;

        foreach (var msg in messages)
        {
            if (msg.IsArchived || !msg.IsForModel)
                continue;

            if (ReferenceEquals(msg, lastUserMsg))
            {
                pastUser = true;
                continue;
            }

            if (pastUser)
                continue;

            var mapped = MessageMapper.ToLlmRole(msg.SemanticRole);
            if (string.Equals(mapped, "assistant", StringComparison.OrdinalIgnoreCase))
                lastAssistant = msg.CreatedUtc;
        }

        return lastAssistant;
    }

    private static string BuildContextBlock(List<string> chunks)
    {
        var contextContent = string.Join("\n\n---\n\n", chunks);
        contextContent = Base64ImageRegex.Replace(contextContent, "[REDACTED BASE64 IMAGE DATA]");
        return $"<retrieved_context>\n{contextContent}\n</retrieved_context>";
    }

    private static ModelSettings BuildModelSettingsFromClientDto(ClientRequestDto dto)
    {
        return new ModelSettings
        {
            Prompt = new PromptSettings
            {
                Temperature = dto.modelSettings?.prompt?.temperature,
                TopP = dto.modelSettings?.prompt?.topP,
                TopK = dto.modelSettings?.prompt?.topK,
                PresencePenalty = dto.modelSettings?.prompt?.presencePenalty,
                FrequencyPenalty = dto.modelSettings?.prompt?.frequencyPenalty,
                MaxTokens = dto.modelSettings?.prompt?.maxTokens,
                Stream = dto.modelSettings?.prompt?.stream,
                Stop = dto.modelSettings?.prompt?.stop,
                ResponseFormat = dto.modelSettings?.prompt?.responseFormat,
                Verbosity = dto.modelSettings?.prompt?.verbosity,
                ReasoningEffort = dto.modelSettings?.prompt?.reasoningEffort,
                Metadata = dto.modelSettings?.prompt?.metadata != null
                    ? new Dictionary<string, string>(dto.modelSettings.prompt.metadata)
                    : null,
                
                Thinking = dto.modelSettings?.prompt?.enableThinking ?? dto.modelSettings?.prompt?.thinking,
                ReasoningBudgetTokens = dto.modelSettings?.prompt?.reasoningBudgetTokens
            },
            ContextSynthesis = new ContextSynthesisSettings
            {
                MinRelevanceScore = dto.modelSettings?.minRelevanceScore
            }
        };
    }
}
