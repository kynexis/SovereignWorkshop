using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Tests.Fakes;

public class FakeEmbeddingProvider : IEmbeddingProvider
{
    public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType type, CancellationToken cancellationToken = default)
    {
        var list = new List<ReadOnlyMemory<float>>();
        foreach(var _ in texts) list.Add(new float[] { 0.1f, 0.2f, 0.3f }.AsMemory());
        return Task.FromResult((IReadOnlyList<ReadOnlyMemory<float>>)list);
    }
}