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
        // Delegate to the new chunks-aware overload for unified behavior
        var single = string.IsNullOrWhiteSpace(injectedContext) ? null : new[] { injectedContext! };
        return BuildFromClientDto(incomingClient, sessionMessages, single, toolsXml, functionDefinitionsJson, overrides,
            useDeveloperRole);
    }

    // New overload: accept optional list of injected context chunks
    public static LLMRequest BuildFromClientDto(
        ClientRequestDto incomingClient,
        IEnumerable<ServerMessage> sessionMessages,
        IEnumerable<string>? injectedContextChunks = null,
        string? toolsXml = null,
        string? functionDefinitionsJson = null,
        ModelSettings? overrides = null,
        bool useDeveloperRole = false)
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

        // 1) Initialize our single, unified system prompt builder
        var unifiedSystemPrompt = new StringBuilder();

        // 2) Append tools and system instructions if they exist
        if (!string.IsNullOrWhiteSpace(toolsXml))
            unifiedSystemPrompt.AppendLine(toolsXml);

        if (!string.IsNullOrWhiteSpace(incomingClient.systemInstructions))
            unifiedSystemPrompt.AppendLine(incomingClient.systemInstructions);

        // 3) Append the ephemeral context chunks directly into this single system block
        if (injectedContextChunks != null && injectedContextChunks.Any())
        {
            unifiedSystemPrompt.AppendLine("\n### EXOGENOUS CONTEXT (Librarian)");
            unifiedSystemPrompt.AppendLine(
                "Use the following retrieved information to help answer the user query if relevant:");

            foreach (var chunk in injectedContextChunks)
            {
                if (string.IsNullOrWhiteSpace(chunk)) continue;
                unifiedSystemPrompt.AppendLine($"- {chunk.Trim()}");
            }
        }

        // 4) Insert EXACTLY ONE system/developer message at the absolute start of history
        if (unifiedSystemPrompt.Length > 0)
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(useDeveloperRole ? "developer" : "system"),
                Content = unifiedSystemPrompt.ToString().Trim()
            });
        }

        // 5) Map the remaining non-system messages (User / Assistant chat history)
        foreach (var msg in sessionMessages.Where(m =>
                 {
                     var mapped = MessageMapper.ToLlmRole(m.SemanticRole);
                     return !(string.Equals(mapped, "system", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(mapped, "developer", StringComparison.OrdinalIgnoreCase))
                            && m.IsForModel;
                 }))
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(msg.SemanticRole),
                Content = string.Join(" ", msg.Contents.Select(c =>
                {
                    var textPart = string.IsNullOrWhiteSpace(c.Text) ? null : c.Text.Trim();

                    if (!string.IsNullOrWhiteSpace(c.AttachmentId))
                    {
                        var name = !string.IsNullOrWhiteSpace(textPart) ? textPart : "(attachment)";
                        return $"{name} [Attachment:{c.AttachmentId}|{c.MediaType ?? "unknown"}]";
                    }

                    if (!string.IsNullOrWhiteSpace(c.DataUri))
                        return $"{(textPart ?? "(inline attachment)")} [InlineAttachment:{(c.MediaType ?? "unknown")}]";

                    return textPart ?? string.Empty;
                }).Where(s => !string.IsNullOrEmpty(s)))
            });
        }

        return llm;
    }

    // existing helper unchanged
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
                    : null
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