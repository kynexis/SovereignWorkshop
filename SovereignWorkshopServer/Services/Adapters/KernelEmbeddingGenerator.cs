using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MEA = Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;

namespace SovereignWorkshopServer.Services.Adapters;

/// <summary>
/// Provides a wrapper around the Kernel-registered MEA<IEmbeddingGenerator/>, ensuring that it is DI-resolvable.
/// This implementation facilitates the use of a kernel-backed embedding generator for local or OpenAI-compatible pathways,
/// while preventing recursive resolution into OpenAiEmbeddingGenerator.
/// </summary>
public sealed class KernelEmbeddingGenerator : MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>
{
    private readonly Kernel _kernel;
    private bool _disposed;

    public KernelEmbeddingGenerator(Kernel kernel)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
    }

    public IReadOnlyDictionary<string, string> Attributes
    {
        get
        {
            // No strong Attributes source here; return empty dictionary by default.
            return new Dictionary<string, string>();
        }
    }

    public async Task<MEA.GeneratedEmbeddings<MEA.Embedding<float>>> GenerateAsync(
        IEnumerable<string> data,
        MEA.EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));

        // Resolve the kernel-registered MEA embedding generator (should be configured in KernelBuilder).
        var kernelImpl = _kernel.GetRequiredService<MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>>();
        if (kernelImpl == null)
        {
            throw new InvalidOperationException(
                "Kernel embedding generator is not configured. Ensure KernelBuilder was configured with an embedding generator (e.g. AddOpenAIEmbeddingGenerator).");
        }

        var generated = await kernelImpl.GenerateAsync(data.ToList(), options, cancellationToken)
            .ConfigureAwait(false);
        return generated;
    }

    public object? GetService(Type serviceType, object? serviceKey) =>
        serviceType?.IsInstanceOfType(this) is true ? this : null;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}