using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel.Connectors.Chroma;
using Microsoft.Extensions.AI;
using SovereignWorkshopServer.Services.Gemini; // Updated using statement
using static SovereignWorkshopServer.WorkshopConstants; // Updated using statement

#pragma warning disable SKEXP0020, SKEXP0001

namespace SovereignWorkshopServer.DependencyInjection;

/// <summary>
/// Helpers to register embedding, Chroma and Semantic Kernel memory services.
/// Call services.AddWorkshopMemory(configuration) from your App.axaml.cs.
/// </summary>
public static class ServiceCollectionExtensions
{
    // Make configuration optional so callers (like App.axaml.cs) that don't have IConfiguration
    // can call the overload without creating a Configuration object.
    public static IServiceCollection AddWorkshopMemory(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        // 1) Read configuration (WorkshopConstants or appsettings)
        var chromaEndpoint = configuration?["Chroma:Endpoint"] ?? DefaultChromaEndpoint;
        var geminiApiKey = configuration?["GeminiEmbed:ApiKey"] ?? GeminiApiKey;
        var gcpProjectId = configuration?["GeminiEmbed:GcpProjectId"] ?? GcpProjectId;
        var gcpRegion = configuration?["GeminiEmbed:GcpRegion"] ?? GcpRegion;
        var geminiModel = configuration?["GeminiEmbed:Model"] ?? TextEmbeddingModel;

        // Register the concrete GeminiEmbeddingGenerator so other services (and AddEmbeddingGenerator) can resolve it.
        services.AddSingleton<GeminiEmbeddingGenerator>(sp =>
        {
            var logger = sp.GetService<ILogger<GeminiEmbeddingGenerator>>() ??
                         NullLogger<GeminiEmbeddingGenerator>.Instance;
            try
            {
                var embedGen = new GeminiEmbeddingGenerator(
                    apiKey: geminiApiKey,
                    projectId: gcpProjectId,
                    region: gcpRegion,
                    model: geminiModel);
                logger.LogDebug("Registered GeminiEmbeddingGenerator (Model={Model})", geminiModel);
                return embedGen;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to create GeminiEmbeddingGenerator");
                throw;
            }
        });

        // ---- Register the generic IEmbeddingGenerator pipeline so we can adapt to SK's obsolete interface ----
        // Register the already-registered GeminiEmbeddingGenerator instance as the inner IEmbeddingGenerator.
        // The EmbeddingGenerator builder expects a factory that returns an IEmbeddingGenerator; resolve the concrete instance we registered above.
        services.AddEmbeddingGenerator(sp =>
        {
            var gem = sp.GetRequiredService<GeminiEmbeddingGenerator>();
            return gem;
        });


        // 3) Register the Chroma client. Use NullLoggerFactory by default; app may override logger factory.
        services.AddSingleton<ChromaClient>(sp =>
        {
            var loggerFactory = sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
            var logger = loggerFactory.CreateLogger<ChromaClient>();
            logger.LogDebug("Creating ChromaClient for endpoint {Endpoint}", chromaEndpoint);
            return new ChromaClient(chromaEndpoint, loggerFactory);
        });

        // 4) Register the ChromaMemoryStore adapter for Semantic Kernel
        services.AddSingleton<ChromaMemoryStore>(sp =>
        {
            var client = sp.GetRequiredService<ChromaClient>();
            return new ChromaMemoryStore(client);
        });

        // 5) Register the ISemanticTextMemory built via MemoryBuilder.
        //    Use MemoryBuilder.WithMemoryStore(...) and WithTextEmbeddingGeneration(...) (matches your MemoryBuilder.cs)
        services.AddSingleton<ISemanticTextMemory>(sp =>
        {
            var memoryStore = sp.GetRequiredService<ChromaMemoryStore>();
            // Resolve the generic IEmbeddingGenerator and convert it to the SK ITextEmbeddingGenerationService
            // using the provided extension method AsTextEmbeddingGenerationService.
            var embeddingGenerator =
                sp.GetRequiredService<IEmbeddingGenerator<string,
                    Embedding<float>>>();
            var textEmbeddingService = embeddingGenerator.AsTextEmbeddingGenerationService(sp);

            try
            {
                var builder = new MemoryBuilder()
                    .WithMemoryStore(memoryStore) // IMemoryStore
                    .WithTextEmbeddingGeneration(textEmbeddingService); // ITextEmbeddingGenerationService (adapter)

                var built = builder.Build();

                if (built is { } semanticMemory)
                {
                    return semanticMemory;
                }

                throw new InvalidOperationException(
                    "MemoryBuilder.Build() did not return ISemanticTextMemory. Update this registration to match your SK package's return type.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "Failed to construct ISemanticTextMemory. Verify MemoryBuilder API and registered types.", ex);
            }
        });

        return services;
    }
}
