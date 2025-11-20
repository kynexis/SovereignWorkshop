using Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshopServer.Services.Adapters;

public class OpenAiEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly IEmbeddingProvider _embeddingProvider;
    private bool _disposed;

    // Now depends on the extracted IEmbeddingProvider (no direct ILLMClient dependency).
    public OpenAiEmbeddingGenerator(IEmbeddingProvider embeddingProvider)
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

        // Call into the underlying IEmbeddingProvider (may be kernel-backed or a direct HTTP provider).
        // Wrap the call to log / surface provider HTTP response bodies when the provider's client throws
        // a ClientResultException from the OpenAI client (or similar SDK exceptions).
        try
        {
            var embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(data, embeddingType, cancellationToken)
                .ConfigureAwait(false);

            return new GeneratedEmbeddings<Embedding<float>>(embeddings.Select(e => new Embedding<float>(e.ToArray()))
                .ToList());
        }
        catch (Exception ex)
        {
            // Attempt to extract richer information for SDK-style HTTP errors (e.g. System.ClientModel.ClientResultException)
            try
            {
                // Avoid adding a direct dependency on the SDK's type by using the full type name.
                var creType = Type.GetType("System.ClientModel.ClientResultException, System.ClientModel");
                if (creType != null && creType.IsInstanceOfType(ex))
                {
                    // Try to read Response.Content if present on that exception type.
                    var responseProp = creType.GetProperty("Response");
                    if (responseProp != null)
                    {
                        var responseObj = responseProp.GetValue(ex);
                        if (responseObj is System.Net.Http.HttpResponseMessage httpResp && httpResp.Content != null)
                        {
                            var body = await httpResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                            throw new InvalidOperationException($"Embedding provider failed: {ex.Message}. Response body: {body}", ex);
                        }
                    }
                }
            }
            catch
            {
                // If any reflection or read fails, fall through to rethrow the original exception below.
            }

            // Fallback: rethrow original exception with minimal additional context.
            throw;
        }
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