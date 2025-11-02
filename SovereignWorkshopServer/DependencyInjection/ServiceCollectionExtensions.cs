using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel.Memory;
using SovereignWorkshopServer.Services.Adapters;
using SovereignWorkshopServer.Services.Chroma;
using SovereignWorkshopServer.Interfaces;

#pragma warning disable SKEXP0020, SKEXP0001

namespace SovereignWorkshopServer.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddWorkshopMemory(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        var chromaEndpoint = configuration?["Chroma:Endpoint"] ?? "http://127.0.0.1:8000";

        // Register GenericEmbeddingGenerator to use the ILLMClient for embeddings
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, GenericEmbeddingGenerator>();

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
