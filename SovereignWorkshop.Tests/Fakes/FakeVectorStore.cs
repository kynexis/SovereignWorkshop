using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.RAG;

namespace SovereignWorkshop.Tests.Fakes;

/// <summary>
/// A minimal fake implementation of IVectorStore that performs no operations.
/// Useful for tests where vector store functionality is not being exercised.
/// </summary>
public class FakeVectorStore : IVectorStore
{
    public Task UpsertEmbeddingsForRevelationAsync(Guid revelationItemId, string collectionName, CancellationToken ct = default)
    {
        // This is a no-op for testing purposes.
        return Task.CompletedTask;
    }

    public Task UpsertVectorsAsync(string collectionName, IEnumerable<VectorRecord> vectors, CancellationToken ct = default)
    {
        // This is a no-op for testing purposes.
        return Task.CompletedTask;
    }
}