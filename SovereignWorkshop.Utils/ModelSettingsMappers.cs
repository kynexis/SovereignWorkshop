using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Utils;

public static class ModelSettingsMapper
{
    public static ModelSettings? Map(ClientModelSettings? client)
    {
        if (client is null) return null;

        var mapped = new ModelSettings
        {
            Prompt = client.prompt is not null
                ? new PromptSettings
                {
                    Temperature = client.prompt.temperature,
                    TopP = client.prompt.topP,
                    TopK = client.prompt.topK,
                    PresencePenalty = client.prompt.presencePenalty,
                    FrequencyPenalty = client.prompt.frequencyPenalty,
                    NumPredict = client.prompt.numPredict,
                    MaxTokens = client.prompt.maxTokens,
                    Seed = client.prompt.seed,
                    Stream = client.prompt.stream,
                    Stop = client.prompt.stop,
                    Verbosity = client.prompt.verbosity,
                    ReasoningEffort = client.prompt.reasoningEffort,
                    Grammar = client.prompt.grammar,
                    Metadata = client.prompt.metadata,
                    Thinking = client.prompt.enableThinking ?? client.prompt.thinking,
                    ReasoningBudgetTokens = client.prompt.reasoningBudgetTokens
                }
                : null,
        };

        if (client.contextSynthesis is not null)
        {
            mapped = mapped with
            {
                ContextSynthesis = new ContextSynthesisSettings
                {
                    MinRelevanceScore = client.minRelevanceScore,
                    Temperature = client.contextSynthesis.temperature,
                    MaxOutputTokens = client.contextSynthesis.maxOutputTokens,
                    InjectedContextTokenBudget = client.contextSynthesis.injectedContextTokenBudget,
                    Style = client.contextSynthesis.style
                }
            };
        }

        return mapped;
    }
}
