using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel.Memory;
using SovereignWorkshopServer.Services.Chroma;
using SovereignWorkshopServer.Services.Gemini;
using static SovereignWorkshopServer.WorkshopConstants;

#pragma warning disable SKEXP0020, SKEXP0001

namespace SovereignWorkshopServer.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddWorkshopMemory(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        var chromaEndpoint = configuration?["Chroma:Endpoint"] ?? "http://127.0.0.1:8000";
        var geminiApiKey = configuration?["GeminiEmbed:ApiKey"] ?? GeminiApiKey;
        var gcpProjectId = configuration?["GeminiEmbed:GcpProjectId"] ?? GcpProjectId;
        var gcpRegion = configuration?["GeminiEmbed:GcpRegion"] ?? GcpRegion;
        var geminiModel = configuration?["GeminiEmbed:Model"] ?? TextEmbeddingModel;

        services.AddSingleton<GeminiEmbeddingGenerator>(sp =>
        {
            try
            {
                var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
                return new GeminiEmbeddingGenerator(
                    httpClientFactory,
                    apiKey: geminiApiKey,
                    // projectId: gcpProjectId,
                    // region: gcpRegion,
                    model: geminiModel);
            }
            catch (Exception ex)
            {
                var logger = sp.GetService<ILogger<GeminiEmbeddingGenerator>>() ?? NullLogger<GeminiEmbeddingGenerator>.Instance;
                logger.LogError(ex, "Failed to create GeminiEmbeddingGenerator");
                throw;
            }
        });

        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp => sp.GetRequiredService<GeminiEmbeddingGenerator>());

        services.AddHttpClient<ChromaClient>(client =>
        {
            client.BaseAddress = new Uri(chromaEndpoint);
        });

        services.AddSingleton<IMemoryStore, CustomChromaMemoryStore>();

        services.AddSingleton<ISemanticTextMemory>(sp =>
        {
            var memoryStore = sp.GetRequiredService<IMemoryStore>();
            var embeddingGenerator = sp.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
            var textEmbeddingService = embeddingGenerator.AsTextEmbeddingGenerationService(sp);

            return new MemoryBuilder()
                .WithMemoryStore(memoryStore)
                .WithTextEmbeddingGeneration(textEmbeddingService)
                .Build();
        });

        return services;
    }
}
