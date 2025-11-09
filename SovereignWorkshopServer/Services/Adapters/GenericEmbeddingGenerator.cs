using Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshopServer.Services.Adapters;

public class GenericEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly IServiceProvider _serviceProvider;
    private bool _disposed;

    // Resolve ILLMClient lazily from the provider to avoid constructor-time circular dependency.
    public GenericEmbeddingGenerator(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    public IReadOnlyDictionary<string, string> Attributes
    {
        get
        {
            // Try to provide attributes by resolving the current ILLMClient if available.
            var client = (ILLMClient?)_serviceProvider.GetService(typeof(ILLMClient));
            return client?.Attributes ?? new Dictionary<string, string>();
        }
    }

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> data, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        // Resolve the current ILLM client from DI at call time.
        var llmClient = (ILLMClient?)_serviceProvider.GetService(typeof(ILLMClient));
        if (llmClient == null)
        {
            throw new InvalidOperationException("No ILLMClient is registered in DI. Ensure an ILLMClient implementation is registered for the current scope.");
        }

        // Determine EmbeddingType based on options or default to Document
        EmbeddingType embeddingType = EmbeddingType.Document;
        if (options?.AdditionalProperties?.TryGetValue("EmbeddingType", out var typeObj) == true && typeObj is EmbeddingType typeValue)
        {
            embeddingType = typeValue;
        }

        var embeddings = await llmClient.GenerateEmbeddingsAsync(data, embeddingType, cancellationToken).ConfigureAwait(false);

        // Map to MEA GeneratedEmbeddings<Embedding<float>>
        return new GeneratedEmbeddings<Embedding<float>>(embeddings.Select(e => new Embedding<float>(e.ToArray())).ToList());
    }

    public object? GetService(Type serviceType, object? serviceKey) => serviceType?.IsInstanceOfType(this) is true ? this : null;

    // Generator does not own the ILLMClient lifetime, so Dispose is a safe no-op.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}