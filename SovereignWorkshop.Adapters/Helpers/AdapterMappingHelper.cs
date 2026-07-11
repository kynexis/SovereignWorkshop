using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Adapters.Helpers;

public static class AdapterMappingHelper
{
    public sealed record AdapterDefaults(float Temperature = 0.5f, float TopP = 0.95f, int MaxTokens = 10000, int TopK = 25);

    public static (float temperature, float topP, int maxTokens, int topK, bool stream, int? seed, int? numPredict) MapCorePromptSettings(
        ModelSettings? modelSettings,
        ILogger logger,
        AdapterDefaults defaults)
    {
        var prompt = modelSettings?.Prompt;

        float temperature = prompt?.Temperature ?? defaults.Temperature;
        float topP = prompt?.TopP ?? defaults.TopP;
        int maxTokens = prompt?.MaxTokens ?? defaults.MaxTokens;
        int topK = prompt?.TopK ?? defaults.TopK;
        bool stream = prompt?.Stream ?? false;
        int? seed = prompt?.Seed;
        int? numPredict = prompt?.NumPredict;

        temperature = Math.Clamp(temperature, 0f, 2f);
        topP = Math.Clamp(topP, 0f, 1f);
        if (maxTokens <= 0) maxTokens = defaults.MaxTokens;

        logger.LogDebug("AdapterMappingHelper: resolved temperature={Temp}, topP={TopP}, maxTokens={MaxTokens}, topK={TopK}, stream={Stream}, seed={Seed}, num_predict={NumPredict}",
            temperature, topP, maxTokens, topK, stream, seed, numPredict);

        return (temperature, topP, maxTokens, topK, stream, seed, numPredict);
    }
}
