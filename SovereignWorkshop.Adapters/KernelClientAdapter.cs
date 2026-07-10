using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using SovereignWorkshop.Adapters.Helpers;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using MEA = Microsoft.Extensions.AI;

namespace SovereignWorkshop.Adapters;

public class KernelClientAdapter : ILLMClient, IEmbeddingProvider
{
    private readonly Kernel _kernel;
    private readonly ILogger<KernelClientAdapter> _logger;
    private readonly IServiceProvider _serviceProvider;

    public IReadOnlyDictionary<string, string> Attributes
    {
        get
        {
            var chatService = _kernel.GetRequiredService<IChatCompletionService>();
            string modelId = string.Empty;
            if (chatService.Attributes != null && chatService.Attributes.TryGetValue("ModelId", out var mid))
            {
                modelId = mid?.ToString() ?? string.Empty;
            }

            return new Dictionary<string, string>
            {
                { "Type", "chat" },
                { "Provider", "SemanticKernel" },
                { "ModelId", modelId }
            };
        }
    }

    // Note: removed direct OpenAiEmbeddingGenerator parameter to avoid constructor-time cycle.
    public KernelClientAdapter(Kernel kernel, ILogger<KernelClientAdapter> logger, IServiceProvider serviceProvider)
    {
        _kernel = kernel;
        _logger = logger;
        _serviceProvider = serviceProvider;
    }

    public async Task<LLMResponse> GetResponseAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        var chatService = _kernel.GetRequiredService<IChatCompletionService>();
        var history = new ChatHistory();

        // Preserve system/developer/assistant/user semantics when building SK ChatHistory.
        foreach (var message in request.History)
        {
            var lowerRole = (message.Role ?? string.Empty).ToLowerInvariant();
            var role = lowerRole switch
            {
                "user" => AuthorRole.User,
                "assistant" or "model" => AuthorRole.Assistant,
                "system" => AuthorRole.System,
                "developer" => AuthorRole.Developer,
                "tool" => AuthorRole.Tool,
                _ => AuthorRole.User
            };
            history.AddMessage(role, message.Content);
        }

        // Map and log model settings (use AdapterMappingHelper)
        var defaults = new AdapterMappingHelper.AdapterDefaults(); // tune defaults per adapter if needed
        var (temperature, topP, maxTokens, topK, stream, seed, numPredict) = AdapterMappingHelper.MapCorePromptSettings(
            request.ModelSettings, _logger, defaults, prov => prov?.OpenAI);

        AdapterMappingHelper.ApplyToolFlags(request.ModelSettings, _logger);

        _logger.LogDebug(
            "KernelClientAdapter: Sending ChatHistory with {Count} messages. Resolved settings: temperature={Temp}, topP={TopP}, maxTokens={MaxTokens}, topK={TopK}, stream={Stream}",
            request.History.Count, temperature, topP, maxTokens, topK, stream);

        var result = await chatService.GetChatMessageContentAsync(history, null, _kernel, cancellationToken);

        return new LLMResponse { Content = result.Content };
    }

    public IAsyncEnumerable<string> StreamChatAsync(LLMRequest request, CancellationToken ct = default)
    {
        throw new NotImplementedException();
    }

    public Task<StreamingResponse> StreamWithToolExtractionAsync(LLMRequest request, Action<string> onToken, Action<string> onThinkingToken, CancellationToken ct = default)
    {
        throw new NotImplementedException();
    }

    public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId,
        CancellationToken cancellationToken = default)
    {
        if (messages == null) return Task.FromResult(0);

        // Fallback for non-Gemini models: use a character-based heuristic.
        var totalChars = messages.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0);
        var estimatedTokens = (int)Math.Ceiling(totalChars / 4.0);

        _logger.LogDebug("KernelClientAdapter: Estimated token count using heuristic: {EstimatedTokens}",
            estimatedTokens);

        return Task.FromResult(estimatedTokens);
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts,
        EmbeddingType embeddingType, CancellationToken cancellationToken = default)
    {
        if (texts == null) return Array.Empty<ReadOnlyMemory<float>>();

        // Prefer the kernel's internal MEA IEmbeddingGenerator if present (use kernel.Services to avoid KernelException).
        var kernelEmbeddingGenerator =
            _kernel.Services.GetService<MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>>();
        
        _logger.LogDebug("KernelClientAdapter: kernelImpl resolved = {KernelImplType}", kernelEmbeddingGenerator?.GetType().FullName ?? "null");

        if (kernelEmbeddingGenerator is not null)
        {
            try
            {
                // Try to log inner metadata if available (OpenTelemetry wrapper / OpenAI wrapper)
                _logger.LogDebug("KernelImpl.ToString(): {KernelImpl}", kernelEmbeddingGenerator.ToString());
            }
            catch { /* ignore logging errors */ }
        }
        
        if (kernelEmbeddingGenerator != null)
        {
            var options = new MEA.EmbeddingGenerationOptions
            {
                AdditionalProperties = new MEA.AdditionalPropertiesDictionary { { "EmbeddingType", embeddingType } }
            };

            var generated = await kernelEmbeddingGenerator.GenerateAsync(texts.ToList(), options, cancellationToken)
                .ConfigureAwait(false);
            var embeddings = new List<ReadOnlyMemory<float>>();
            if (generated != null)
            {
                foreach (var e in generated)
                {
                    embeddings.Add(e.Vector);
                }
            }

            return embeddings;
        }

        // Fallback: resolve MEA embedding generator from IServiceProvider (application DI), but guard against recursion.
        var optionsFallback = new MEA.EmbeddingGenerationOptions
        {
            AdditionalProperties = new MEA.AdditionalPropertiesDictionary { { "EmbeddingType", embeddingType } }
        };

        var embeddingGenerator =
            (MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>?)_serviceProvider.GetService(
                typeof(MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>));
        if (embeddingGenerator == null)
        {
            throw new InvalidOperationException(
                "No embedding mechanism available: Kernel has no MEA IEmbeddingGenerator and none is registered in app DI.");
        }

        // Prevent calling back into OpenAiEmbeddingGenerator which would cause recursion.
        if (embeddingGenerator.GetType().Name.Contains("OpenAiEmbeddingGenerator", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Refusing to call OpenAiEmbeddingGenerator from KernelClientAdapter to avoid recursion. Ensure a kernel-backed MEA embedding generator is configured when UseLocalLLM is enabled.");
        }

        var generatedFallback = await embeddingGenerator
            .GenerateAsync(texts.ToList(), optionsFallback, cancellationToken)
            .ConfigureAwait(false);
        var embeddingsFallback = new List<ReadOnlyMemory<float>>();
        if (generatedFallback != null)
        {
            foreach (var e in generatedFallback)
            {
                embeddingsFallback.Add(e.Vector);
            }
        }

        return embeddingsFallback;
    }
}