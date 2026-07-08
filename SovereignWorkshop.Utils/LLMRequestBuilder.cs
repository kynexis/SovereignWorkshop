using System.Text;
using System.Text.RegularExpressions;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Utils;

public static class LLMRequestBuilder
{
    // Matches base64 data URIs inside prompt strings to prevent llama-server auto-parsing
    private static readonly Regex Base64ImageRegex = new(
        @"data:image\/[a-zA-Z0-9.-]+;base64,[a-zA-Z0-9+\/=\s\r\n""']+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static LLMRequest BuildFromClientDto(
        ClientRequestDto incomingClient,
        IEnumerable<ServerMessage> sessionMessages,
        IEnumerable<string>? injectedContextChunks = null,
        string? toolsXml = null,
        string? functionDefinitionsJson = null,
        ModelSettings? overrides = null,
        bool useDeveloperRole = false,
        Dictionary<string, (string MediaType, string Base64)>? imageBase64Map = null)
    {
        var derivedSettings = overrides ?? BuildModelSettingsFromClientDto(incomingClient);

        var llm = new LLMRequest
        {
            ModelSettings = derivedSettings,
            FunctionDefinitionsJson = functionDefinitionsJson,
            Metadata = !string.IsNullOrWhiteSpace(functionDefinitionsJson)
                ? new Dictionary<string, object> { { "function_definitions", functionDefinitionsJson } }
                : null
        };

        // 1) System prompt initialization
        var unifiedSystemPrompt = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(toolsXml))
            unifiedSystemPrompt.AppendLine(toolsXml);

        if (!string.IsNullOrWhiteSpace(incomingClient.systemInstructions))
            unifiedSystemPrompt.AppendLine(incomingClient.systemInstructions);

        if (unifiedSystemPrompt.Length > 0)
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(useDeveloperRole ? "developer" : "system"),
                Content = unifiedSystemPrompt.ToString().Trim()
            });
        }

        // 2) Map remaining chat messages
        int? lastUserMessageIndex = null;

        foreach (var msg in sessionMessages.Where(m =>
                  {
                      if (m.IsArchived) return false;
                      var mapped = MessageMapper.ToLlmRole(m.SemanticRole);
                      return !(string.Equals(mapped, "system", StringComparison.OrdinalIgnoreCase)
                               || string.Equals(mapped, "developer", StringComparison.OrdinalIgnoreCase))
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
                // Standard polymorphic OpenAI part list
                finalContent = contentPartsList;
            }
            else
            {
                // Fallback to text string for backwards compatibility with non-multimodal pipelines
                var rawJoinedText = string.Join("\n\n", contentPartsList
                    .Select(p => p.GetType().GetProperty("text")?.GetValue(p) as string)
                    .Where(s => !string.IsNullOrEmpty(s)));

                // DYNAMIC HEALING: Redact any un-redacted base64 strings loaded from legacy DB history
                finalContent = Base64ImageRegex.Replace(rawJoinedText, "[REDACTED BASE64 IMAGE DATA]");
            }

            var mappedRole = MessageMapper.ToLlmRole(msg.SemanticRole);
            
            // Add the message to history first
            llm.History.Add(new LLMMessage
            {
                Role = mappedRole,
                Content = finalContent
            });

            // Set index targeting the actual position in history
            if (string.Equals(mappedRole, "user", StringComparison.OrdinalIgnoreCase))
            {
                lastUserMessageIndex = llm.History.Count - 1;
            }
        }

        // 3) Append ephemeral context to the last user message
        if (injectedContextChunks != null && injectedContextChunks.Any() && lastUserMessageIndex.HasValue)
        {
            var effectiveChunks = injectedContextChunks
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .ToList();

            if (effectiveChunks.Any())
            {
                var contextBlock = BuildContextBlock(effectiveChunks);
                var targetMessage = llm.History[lastUserMessageIndex.Value];

                if (targetMessage.Content is string existingText)
                {
                    targetMessage.Content = existingText + "\n\n" + contextBlock;
                }
                else if (targetMessage.Content is IList<object> contentParts)
                {
                    contentParts.Add(new { type = "text", text = contextBlock });
                }
            }
        }

        return llm;
    }

    private static string BuildContextBlock(List<string> chunks)
    {
        var contextContent = string.Join("\n\n---\n\n", chunks);
        
        // Redact base64 image patterns from prompt context to insulate llama-server
        contextContent = Base64ImageRegex.Replace(contextContent, "[REDACTED BASE64 IMAGE DATA]");
        
        return $"<context>\n{contextContent}\n</context>";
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
            Tools = new ToolSettings
            {
                UseGoogleSearch = dto.modelSettings?.tools?.useGoogleSearch,
                UseCodeExecution = dto.modelSettings?.tools?.useCodeExecution,
                UseGrounding = dto.modelSettings?.tools?.useGrounding,
                UseUrlContext = dto.modelSettings?.tools?.useUrlContext,
                UseComputerUse = dto.modelSettings?.tools?.useComputerUse,
                UseFileSearch = dto.modelSettings?.tools?.useFileSearch
            },
            ContextSynthesis = new ContextSynthesisSettings
            {
                MinRelevanceScore = dto.modelSettings?.minRelevanceScore
            }
        };
    }
}