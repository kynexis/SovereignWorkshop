using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Chat.Utils;

public static class AdapterMappingHelper
{
    // Defaults container you can extend for adapter-specific defaults
    public sealed record AdapterDefaults(float Temperature = 0.5f, float TopP = 0.95f, int MaxTokens = 10000, int TopK = 40);

    // Extract core values for adapters with simple precedence:
    // Provider override (if present) -> generic prompt settings -> adapter defaults
    public static (float temperature, float topP, int maxTokens, int topK, bool stream, int? seed, int? numPredict) MapCorePromptSettings(
        ModelSettings? modelSettings,
        ILogger logger,
        AdapterDefaults defaults,
        Func<ProviderOverrides?, OpenAIOverrides?> openAiPicker = null)
    {
        var prompt = modelSettings?.Prompt;
        var providerOpenAi = openAiPicker?.Invoke(modelSettings?.Provider) ?? modelSettings?.Provider?.OpenAI;

        float temperature = prompt?.Temperature ?? defaults.Temperature;
        float topP = prompt?.TopP ?? defaults.TopP;
        int maxTokens = providerOpenAi?.MaxCompletionTokens
                        ?? prompt?.MaxTokens
                        ?? defaults.MaxTokens;
        int topK = prompt?.TopK ?? defaults.TopK;
        bool stream = prompt?.Stream ?? false;

        // new: optional provider-level deterministic seed and num_predict (provider naming may differ)
        int? seed = prompt?.Seed;
        int? numPredict = prompt?.NumPredict;

        // Validate/clamp sensible ranges
        temperature = Math.Clamp(temperature, 0f, 2f);
        topP = Math.Clamp(topP, 0f, 1f);
        if (maxTokens <= 0) maxTokens = defaults.MaxTokens;

        logger.LogDebug("AdapterMappingHelper: resolved temperature={Temp}, topP={TopP}, maxTokens={MaxTokens}, topK={TopK}, stream={Stream}, seed={Seed}, num_predict={NumPredict}",
            temperature, topP, maxTokens, topK, stream, seed, numPredict);

        return (temperature, topP, maxTokens, topK, stream, seed, numPredict);
    }

    // Apply tooling flags to provider request intent. Provider-specific enabling happens in adapters.
    public static void ApplyToolFlags(ModelSettings? modelSettings, ILogger logger)
    {
        if (modelSettings?.Tools == null)
        {
            logger.LogDebug("AdapterMappingHelper: no ToolSettings present.");
            return;
        }

        if (modelSettings.Tools.UseCodeExecution == true)
            logger.LogDebug("AdapterMappingHelper: UseCodeExecution requested.");

        if (modelSettings.Tools.UseGoogleSearch == true)
            logger.LogDebug("AdapterMappingHelper: UseGoogleSearch requested.");

        if (modelSettings.Tools.UseGrounding == true)
            logger.LogDebug("AdapterMappingHelper: UseGrounding requested.");

        // More tooling flags can be logged/validated here.
    }
}
