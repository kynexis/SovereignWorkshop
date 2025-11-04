using System.Linq;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Mappers;

namespace SovereignWorkshopServer.Utils;

public static class LLMRequestBuilder
{
    // Build canonical LLMRequest from incoming create/request DTO + persisted session messages.

    // New overload: accept the client-side DTO directly
    public static LLMRequest BuildFromClientDto(
        ClientRequestDto incomingClient,
        IEnumerable<ServerMessage> sessionMessages,
        ModelSettings? overrides = null)
    {
        // Build ModelSettings from client DTO
        var derivedSettings = overrides ?? BuildModelSettingsFromClientDto(incomingClient);

        var llm = new LLMRequest
        {
            ModelSettings = derivedSettings
        };

        // Insert system instructions if present on the client DTO
        if (!string.IsNullOrWhiteSpace(incomingClient.systemInstructions))
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole("system"),
                Content = incomingClient.systemInstructions
            });
        }

        // add session messages (filter IsForModel)
        foreach (var msg in sessionMessages.Where(m => m.IsForModel))
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole(msg.SemanticRole),
                Content = string.Join(" ", msg.Contents.Select(c => c.Text).Where(t => !string.IsNullOrEmpty(t)))
            });
        }

        // NOTE: Do NOT append incomingClient.contents here — sessionMessages already contains the persisted user message.
        // Appending both would duplicate user text in history.

        // --- Inject synthesized / retrieved context if present ---
        // ChatController inserts the processed context as the first content part (index 0) before calling BuildFromClientDto.
        // If that pattern is present, treat it as a transient, instruction-like system message appended
        // after the user's persisted message (so order is: session user message, injected context, assistant reply).
        if (incomingClient.contents != null && incomingClient.contents.Count > 0)
        {
            var firstPart = incomingClient.contents[0];
            if (!string.IsNullOrWhiteSpace(firstPart.Text))
            {
                // Use a clear marker so logs and downstream code can recognize injected context easily.
                var injectedText = $"[Retrieved Context]\n{firstPart.Text}";

                // Append as a system-role message (instruction-like), placed after the session messages (including the user msg).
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
            MinRelevanceScore = dto.modelSettings?.minRelevanceScore,
        };
    }
}
