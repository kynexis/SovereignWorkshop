using System.Text;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Utils;

public static class LLMRequestBuilder
{
    // Existing signature kept for backward compatibility
    public static LLMRequest BuildFromClientDto(
        ClientRequestDto incomingClient,
        IEnumerable<ServerMessage> sessionMessages,
        string? injectedContext = null,
        string? toolsXml = null,
        string? functionDefinitionsJson = null,
        ModelSettings? overrides = null,
        bool useDeveloperRole = false)
    {
        var single = string.IsNullOrWhiteSpace(injectedContext) ? null : new[] { injectedContext! };
        return BuildFromClientDto(incomingClient, sessionMessages, single, toolsXml, functionDefinitionsJson, overrides, useDeveloperRole, null);
    }

    // Modernized multi-modal and chunk-aware overload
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

        // Append exogenous context chunks directly into the system block
        if (injectedContextChunks != null && injectedContextChunks.Any())
        {
            unifiedSystemPrompt.AppendLine("\n### EXOGENOUS CONTEXT (Librarian)");
            unifiedSystemPrompt.AppendLine("Use the following retrieved information to help answer the user query if relevant:");

            foreach (var chunk in injectedContextChunks)
            {
                if (string.IsNullOrWhiteSpace(chunk)) continue;
                unifiedSystemPrompt.AppendLine($"- {chunk.Trim()}");
            }
        }

        // Insert exactly one system message at the absolute start of history
        if (unifiedSystemPrompt.Length > 0)
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(useDeveloperRole ? "developer" : "system"),
                Content = unifiedSystemPrompt.ToString().Trim()
            });
        }

        // 2) Map remaining chat messages
        foreach (var msg in sessionMessages.Where(m =>
                 {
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

                // If the part references a pre-loaded image, convert to native OpenAI multimodal payload
                if (!string.IsNullOrWhiteSpace(c.AttachmentId) &&
                    imageBase64Map != null &&
                    imageBase64Map.TryGetValue(c.AttachmentId, out var imageData))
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
                // If it is any other attachment (such as text/code documents), expose the extracted contents inline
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
                // Regular inline text block
                else
                {
                    if (!string.IsNullOrWhiteSpace(textPart))
                    {
                        contentPartsList.Add(new { type = "text", text = textPart });
                    }
                    else if (!string.IsNullOrWhiteSpace(c.DataUri))
                    {
                        // Fallback for remaining base64 markup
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
                finalContent = string.Join("\n\n", contentPartsList
                    .Select(p => p.GetType().GetProperty("text")?.GetValue(p) as string)
                    .Where(s => !string.IsNullOrEmpty(s)));
            }

            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(msg.SemanticRole),
                Content = finalContent
            });
        }

        return llm;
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