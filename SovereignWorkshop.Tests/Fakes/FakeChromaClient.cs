using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Chroma;

namespace SovereignWorkshop.Tests.Fakes;

/// <summary>
/// A minimal fake implementation of IChromaClient that returns stable, predictable results for testing purposes.
/// It does not perform any actual ChromaDB operations.
/// </summary>
public class FakeChromaClient : IChromaClient
{
    private readonly List<ChromaClient.ChromaCollection> _collections = new();
    private readonly Dictionary<string, List<string>> _records = new();

    public Task<List<ChromaClient.ChromaCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_collections);

    public Task<ChromaClient.ChromaCollection?> GetOrCreateCollectionAsync(string name, CancellationToken cancellationToken = default)
    {
        var existing = _collections.FirstOrDefault(c => c.Name == name);
        if (existing != null)
        {
            return Task.FromResult<ChromaClient.ChromaCollection?>(existing);
        }

        var newCollection = new ChromaClient.ChromaCollection
            { Id = Guid.NewGuid().ToString(), Name = name, Dimension = 3 };
        _collections.Add(newCollection);
        return Task.FromResult<ChromaClient.ChromaCollection?>(newCollection);
    }

    public Task UpsertEmbeddingsAsync(string collectionId, string[] ids, IReadOnlyList<float[]> embeddings,
        IReadOnlyList<Dictionary<string, object>> metadatas, CancellationToken cancellationToken = default)
    {
        if (!_records.ContainsKey(collectionId))
        {
            _records[collectionId] = new List<string>();
        }

        _records[collectionId].AddRange(ids);
        return Task.CompletedTask;
    }

    public Task<ChromaClient.ChromaQueryResult> GetRecordsAsync(string collectionId, string[] ids, object? where = null,
        int? limit = null, CancellationToken cancellationToken = default)
    {
        var result = new ChromaClient.ChromaQueryResult
        {
            Ids = new List<List<string>> { new() },
            Documents = new List<List<string>> { new() },
            Metadatas = new List<List<Dictionary<string, object>>> { new() },
            Distances = new List<List<double>> { new() }
        };

        if (_records.TryGetValue(collectionId, out var collectionRecords))
        {
            var foundIds = collectionRecords.Intersect(ids).ToList();
            if (foundIds.Any())
            {
                result.Ids[0] = foundIds;
            }
        }
        
        return Task.FromResult(result);
    }

    public Task<ChromaClient.ChromaQueryResult> QueryEmbeddingsAsync(string collectionId, float[] queryVec, int nResults,
        object? where = null, CancellationToken cancellationToken = default)
    {
        // Return an "empty" result (no distances) so relevance scores are 0
        var res = new ChromaClient.ChromaQueryResult
        {
            Ids = new List<List<string>> { new() },
            Documents = new List<List<string>> { new() },
            Metadatas = new List<List<Dictionary<string, object>>> { new() },
            Distances = new List<List<double>> { new() }
        };
        return Task.FromResult(res);
    }

    public Task DeleteCollectionAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        var collection = _collections.FirstOrDefault(c => c.Id == collectionId || c.Name == collectionId);
        if (collection != null)
        {
            _collections.Remove(collection);
        }
        return Task.CompletedTask;
    }
}