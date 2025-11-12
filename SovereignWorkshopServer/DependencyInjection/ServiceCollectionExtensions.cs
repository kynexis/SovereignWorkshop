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

        // Register OpenAiEmbeddingGenerator to use the ILLMClient for embeddings
        services.AddScoped<IEmbeddingGenerator<string, Embedding<float>>, OpenAiEmbeddingGenerator>();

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
    
    // register the typed ILibrarianClient for the external Librarian service (Phase 0).
    public static IServiceCollection AddLibrarianClient(this IServiceCollection services, IConfiguration? configuration = null)
    {
        var baseUrl = configuration?["Librarian:BaseUrl"] ?? "http://archivist:5000";

        services.AddHttpClient<SovereignWorkshopServer.Clients.ILibrarianClient, SovereignWorkshopServer.Clients.LibrarianClient>(client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(10); // default short timeout for synchronous retrieval calls
        });

        return services;
    }
}
