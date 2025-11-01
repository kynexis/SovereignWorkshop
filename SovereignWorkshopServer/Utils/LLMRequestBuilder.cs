using System.Linq;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Mappers;

namespace SovereignWorkshopServer.Utils;

public static class LLMRequestBuilder
{
    // Build canonical LLMRequest from incoming create/request DTO + persisted session messages.
    // incomingCreate may be CreateMessageRequest or ClientRequestModel depending on your chosen surface.
    public static LLMRequest Build(
        CreateMessageRequest incomingCreate,
        IEnumerable<ServerMessage> sessionMessages,
        ModelSettings? overrides = null)
    {
        var llm = new LLMRequest
        {
            ModelSettings = overrides ?? BuildModelSettingsFromCreate(incomingCreate)
        };

        // insert system instructions first if present
        if (!string.IsNullOrWhiteSpace(incomingCreate.SystemInstructions))
        {
            llm.History.Add(new LLMMessage
            {
                Role = MessageMapper.ToLlmRole("system"),
                Content = incomingCreate.SystemInstructions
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

        return llm;
    }

    private static ModelSettings BuildModelSettingsFromCreate(CreateMessageRequest req)
    {
        return new ModelSettings
        {
            Prompt = new PromptSettings
            {
                Temperature = req.Temperature,
                TopP = req.TopP,
                TopK = req.TopK,
                PresencePenalty = req.PresencePenalty,
                FrequencyPenalty = req.FrequencyPenalty,
                MaxTokens = req.MaxCompletionTokens.HasValue ? (int?)req.MaxCompletionTokens.Value : null, // best-effort mapping
                Stream = req.Stream,
                Stop = req.Stop,
                Verbosity = req.Verbosity,
                ReasoningEffort = req.ReasoningEffort,
                Metadata = req.Metadata
            },
            Tools = new ToolSettings
            {
                UseGoogleSearch = req.UseGoogleSearch,
                UseCodeExecution = req.UseCodeExecution,
                UseGrounding = req.UseGrounding,
                UseUrlContext = req.UseUrlContext,
                UseComputerUse = req.UseComputerUse,
                UseFileSearch = req.UseFileSearch
            },
            MinRelevanceScore = req.MinRelevanceScore
        };
    }
}