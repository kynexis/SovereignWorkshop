using Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshopServer.Services.Adapters;

public class GenericEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly ILLMClient _llmClient;
    private bool _disposed;

    public GenericEmbeddingGenerator(ILLMClient llmClient)
    {
        _llmClient = llmClient;
    }

    public IReadOnlyDictionary<string, string> Attributes => _llmClient.Attributes;

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> data, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        // Determine EmbeddingType based on options or default to Document
        EmbeddingType embeddingType = EmbeddingType.Document;
        if (options?.AdditionalProperties?.TryGetValue("EmbeddingType", out var typeObj) == true && typeObj is EmbeddingType typeValue)
        {
            embeddingType = typeValue;
        }

        var embeddings = await _llmClient.GenerateEmbeddingsAsync(data, embeddingType, cancellationToken);
        return new GeneratedEmbeddings<Embedding<float>>(embeddings.Select(e => new Embedding<float>(e.ToArray())).ToList());
    }

    public object? GetService(Type serviceType, object? serviceKey) => serviceType?.IsInstanceOfType(this) is true ? this : null;

    // Implement IDisposable safely and idempotently.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_llmClient is IDisposable disposable)
            {
                disposable.Dispose();
            }
            // If concrete ILLMClient does not implement IDisposable, nothing to do.
        }
        catch
        {
            // Do not throw from Dispose. Prefer logging here; swallowing avoids breaking DI disposal.
        }
        GC.SuppressFinalize(this);
    }
}