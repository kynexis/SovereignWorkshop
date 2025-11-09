using Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshopServer.Services.Adapters;

public class GenericEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly IEmbeddingProvider _embeddingProvider;
    private bool _disposed;

    // Now depends on the extracted IEmbeddingProvider (no direct ILLMClient dependency).
    public GenericEmbeddingGenerator(IEmbeddingProvider embeddingProvider)
    {
        _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
    }

    public IReadOnlyDictionary<string, string> Attributes
    {
        get
        {
            // No strong Attributes source here; return empty dictionary by default.
            return new Dictionary<string, string>();
        }
    }

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> data,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));

        // Determine EmbeddingType based on options or default to Document
        EmbeddingType embeddingType = EmbeddingType.Document;
        if (options?.AdditionalProperties?.TryGetValue("EmbeddingType", out var typeObj) == true &&
            typeObj is EmbeddingType typeValue)
        {
            embeddingType = typeValue;
        }

        var embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(data, embeddingType, cancellationToken)
            .ConfigureAwait(false);

        return new GeneratedEmbeddings<Embedding<float>>(embeddings.Select(e => new Embedding<float>(e.ToArray()))
            .ToList());
    }

    public object? GetService(Type serviceType, object? serviceKey) =>
        serviceType?.IsInstanceOfType(this) is true ? this : null;

    // Generator doesn't own the provider lifetime; dispose is a safe no-op (idempotent).
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}