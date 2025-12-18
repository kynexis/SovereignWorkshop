using System.Linq;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Mappers;

namespace SovereignWorkshop.Server.Utils;

public static class LLMRequestBuilder
{
    // Build canonical LLMRequest from incoming create/request DTO + persisted session messages.

    // Add optional injectedContext and toolsXml parameters
    public static LLMRequest BuildFromClientDto(
        ClientRequestDto incomingClient,
        IEnumerable<ServerMessage> sessionMessages,
        string? injectedContext = null,
        string? toolsXml = null,
        string? functionDefinitionsJson = null,
        ModelSettings? overrides = null,
        bool useDeveloperRole = false)
    {
        // Build ModelSettings from client DTO
        var derivedSettings = overrides ?? BuildModelSettingsFromClientDto(incomingClient);

        var llm = new LLMRequest
        {
            ModelSettings = derivedSettings,
            // Attach function definitions (convenience) and also expose via Metadata for adapters
            FunctionDefinitionsJson = functionDefinitionsJson,
            Metadata = !string.IsNullOrWhiteSpace(functionDefinitionsJson)
                ? new Dictionary<string, object> { { "function_definitions", functionDefinitionsJson } }
                : null
        };
        
        var systemPrompt = new StringBuilder();
        
        // Prepend tools if provided
        if (!string.IsNullOrWhiteSpace(toolsXml))
        {
            systemPrompt.AppendLine(toolsXml);
        }

        // Append system instructions if present on the client DTO
        if (!string.IsNullOrWhiteSpace(incomingClient.systemInstructions))
        {
            systemPrompt.AppendLine(incomingClient.systemInstructions);
        }
        
        if (systemPrompt.Length > 0)
        {
            llm.History.Add(new LLMMessage
            {
                // Role selection is configurable: use "developer" when useDeveloperRole==true, otherwise "system"
                Role = MessageMapper.ToLlmRole(useDeveloperRole ? "developer" : "system"),
                Content = systemPrompt.ToString()
            });
        }

        // add session messages (filter IsForModel)
        foreach (var msg in sessionMessages.Where(m => m.IsForModel))
        {
            // Do not add system messages from history if we already constructed one
            if (string.Equals(msg.SemanticRole, "System", StringComparison.OrdinalIgnoreCase) && systemPrompt.Length > 0)
            {
                continue;
            }
            
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(msg.SemanticRole),
                // Build content composed of textual parts plus attachment markers so the LLM is aware of attachments.
                Content = string.Join(" ", msg.Contents.Select(c =>
                {
                    // Prefer textual label if available
                    var textPart = string.IsNullOrWhiteSpace(c.Text) ? null : c.Text.Trim();

                    // If the content part references a saved attachment, append an attachment marker.
                    if (!string.IsNullOrWhiteSpace(c.AttachmentId))
                    {
                        // c.Text often holds the filename; include that if present.
                        var name = !string.IsNullOrWhiteSpace(textPart) ? textPart : "(attachment)";
                        return $"{name} [Attachment:{c.AttachmentId}|{c.MediaType ?? "unknown"}]";
                    }

                    // If inline DataUri is still present (not expected after processing) include a marker
                    if (!string.IsNullOrWhiteSpace(c.DataUri))
                    {
                        return $"{(textPart ?? "(inline attachment)")} [InlineAttachment:{(c.MediaType ?? "unknown")}]";
                    }

                    // fallback to plain text or empty string
                    return textPart ?? string.Empty;
                }).Where(s => !string.IsNullOrEmpty(s)))
            });
        }

        // NOTE: Do NOT append incomingClient.contents here — sessionMessages already contains the persisted user message.
        // Appending both would duplicate user text in history.

        // Inject synthesized context if provided by the caller (ChatController). LLMRequestBuilder is the single
        // canonical place to add the injected system instruction to the history, and it will avoid duplication
        // if a matching system message is already present in sessionMessages.
        if (!string.IsNullOrWhiteSpace(injectedContext))
        {
            var injectedText = $"[Retrieved Context]\n{injectedContext.Trim()}";

            // Check whether sessionMessages already contains an equivalent system message (by text).
            bool alreadyExists = sessionMessages.Any(m =>
                string.Equals(m.SemanticRole, "System", StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    string.Join(" ",
                        m.Contents?.Select(c => c.Text).Where(t => !string.IsNullOrEmpty(t)) ??
                        Enumerable.Empty<string>()),
                    injectedContext.Trim(),
                    StringComparison.OrdinalIgnoreCase)
            );

            if (!alreadyExists)
            {
                llm.History.Add(new LLMMessage
                {
                    Role = MessageMapper.ToLlmRole("system"),
                    Content = injectedText
                });
            }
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