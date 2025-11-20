using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace SovereignWorkshopServer.Services.Chroma_Obsolete;

[Experimental("SKEXP0001")]
public class CustomChromaMemoryStore : IMemoryStore
{
    private readonly ChromaClient _chromaClient;

    // Map collection name -> (collectionId, expectedEmbeddingDimension)
    private readonly Dictionary<string, (string Id, int? ExpectedDimension)> _collectionNameToIdMap = new();
    private readonly ILogger<CustomChromaMemoryStore>? _logger;


    // Single constructor used by DI: ChromaClient and ILogger will be injected automatically.
    public CustomChromaMemoryStore(ChromaClient chromaClient, ILogger<CustomChromaMemoryStore> logger)
    {
        _chromaClient = chromaClient;
        _logger = logger;
    }


    public async Task CreateCollectionAsync(string collectionName, CancellationToken cancellationToken = default)
    {
        var collection = await _chromaClient.GetOrCreateCollectionAsync(collectionName, cancellationToken);
        if (collection != null)
        {
            var dim = collection.Dimension is > 0 ? collection.Dimension : null;
            _collectionNameToIdMap[collectionName] = (collection.Id, dim);
            _logger?.LogInformation("CreateCollection: cached collection {Name} -> id={Id}, dimension={Dim}",
                collectionName, collection.Id, dim);
        }
    }

    // Development helper: return a snapshot of the in-memory cached collections (name -> id + expected dimension)
    public IDictionary<string, object> GetCachedCollectionsForDebug()
    {
        var outMap = new Dictionary<string, object>();
        foreach (var kvp in _collectionNameToIdMap)
        {
            outMap[kvp.Key] = new { kvp.Value.Id, kvp.Value.ExpectedDimension };
        }

        return outMap;
    }

    // Development helper: optionally call Chroma to list live collections (uses ChromaClient.ListCollectionsAsync).
    // Exposed async because it performs network IO.
    public async Task<IEnumerable<object>> GetLiveCollectionsForDebugAsync(
        CancellationToken cancellationToken = default)
    {
        var cols = await _chromaClient.ListCollectionsAsync(cancellationToken);
        // Return Dimension safely (null allowed) so diagnostics UI won't crash on deserialization.
        return cols.Select(c => new { c.Id, c.Name, c.Dimension });
    }
                

    public async Task DeleteCollectionAsync(string collectionName, CancellationToken cancellationToken = default)
    {
        if (_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            var collectionId = tuple.Id;
            await _chromaClient.DeleteCollectionAsync(collectionId, cancellationToken);
            _collectionNameToIdMap.Remove(collectionName);
        }
    }


    public async Task<bool> DoesCollectionExistAsync(string collectionName,
        CancellationToken cancellationToken = default)
    {
        var collections = await _chromaClient.ListCollectionsAsync(cancellationToken);
        return collections.Any(c => c.Name == collectionName);
    }

    public async IAsyncEnumerable<string> GetCollectionsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var collections = await _chromaClient.ListCollectionsAsync(cancellationToken);
        foreach (var collection in collections)
        {
            yield return collection.Name;
        }
    }

    // will attempt to discover collection from Chroma if not cached.
    public async Task<string?> GetCollectionIdAsync(string collectionName,
        CancellationToken cancellationToken = default)
    {
        // Fast path: in-memory map
        if (_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            return tuple.Id;
        }

        // Not in-memory — attempt to discover from Chroma and cache result
        try
        {
            var collections = await _chromaClient.ListCollectionsAsync(cancellationToken);
            var existing = collections.FirstOrDefault(c =>
                string.Equals(c.Name, collectionName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                var dim = existing.Dimension is > 0 ? existing.Dimension : null;
                _collectionNameToIdMap[collectionName] = (existing.Id, dim);
                _logger?.LogInformation(
                    "Discovered existing Chroma collection for session {CollectionName} -> id={CollectionId}, dimension={Dim}",
                    collectionName, existing.Id, dim);
                return existing.Id;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to discover Chroma collection for {CollectionName}", collectionName);
        }

        return null;
    }


    public async Task<MemoryRecord?> GetAsync(string collectionName, string key, bool withEmbedding = false,
        CancellationToken cancellationToken = default)
    {
        // ChromaDB does not support fetching a single record by ID directly in v2 API.
        // This would require a workaround like querying with a metadata filter.
        // For now, we return null as this method is not critical for our RAG implementation.
        return await Task.FromResult<MemoryRecord?>(null);
    }

    public async IAsyncEnumerable<MemoryRecord> GetBatchAsync(string collectionName, IEnumerable<string> keys,
        bool withEmbeddings = false, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Similar to GetAsync, this is not straightforward to implement with ChromaDB v2.
        // We will leave it empty for now.
        yield break;
    }

    public async Task RemoveAsync(string collectionName, string key, CancellationToken cancellationToken = default)
    {
        if (_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            // ChromaDB v2 requires deleting by a where clause, not just an ID.
            // This is a simplification.
            await _chromaClient.DeleteCollectionAsync(tuple.Id, cancellationToken);
            _collectionNameToIdMap.Remove(collectionName);
        }
    }


    public async Task RemoveBatchAsync(string collectionName, IEnumerable<string> keys,
        CancellationToken cancellationToken = default)
    {
        if (_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            var collectionId = tuple.Id;
            // ChromaDB v2 does not have a direct batch remove by keys.
            // We will delete the entire collection for now as a simplification.
            await _chromaClient.DeleteCollectionAsync(collectionId, cancellationToken);
            _collectionNameToIdMap.Remove(collectionName);
        }
    }


    public async Task<string> UpsertAsync(string collectionName, MemoryRecord record,
        CancellationToken cancellationToken = default)
    {
        if (!_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            throw new InvalidOperationException(
                $"Collection '{collectionName}' not found in map. Call CreateCollectionAsync first.");
        }

        var collectionId = tuple.Id;

        var metadata = new Dictionary<string, object>
        {
            { "text", record.Metadata.Text },
            { "description", record.Metadata.Description ?? string.Empty },
            { "additional_metadata", record.Metadata.AdditionalMetadata ?? string.Empty }
        };
        var emb = record.Embedding.ToArray();

        // Validate or set expected dimension
        var actualLen = emb.Length;
        if (tuple.ExpectedDimension.HasValue)
        {
            if (tuple.ExpectedDimension.Value != actualLen)
            {
                throw new InvalidOperationException(
                    $"Embedding dimensionality mismatch for collection '{collectionName}' (id: '{collectionId}'). Expected {tuple.ExpectedDimension.Value}, got {actualLen}.");
            }
        }
        else
        {
            // set expected dimension based on first upsert
            _collectionNameToIdMap[collectionName] = (collectionId, actualLen);
        }

        await _chromaClient.UpsertEmbeddingsAsync(collectionId, new[] { record.Metadata.Id }, new[] { emb },
            new[] { metadata }, cancellationToken);
        return record.Metadata.Id;
    }


    public async IAsyncEnumerable<string> UpsertBatchAsync(string collectionName, IEnumerable<MemoryRecord> records,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            throw new InvalidOperationException(
                $"Collection '{collectionName}' not found in map. Call CreateCollectionAsync first.");
        }

        var collectionId = tuple.Id;

        var recordList = records.ToList();
        if (!recordList.Any())
        {
            yield break;
        }

        var ids = recordList.Select(r => r.Metadata.Id).ToArray();
        var embeddings = recordList.Select(r => r.Embedding.ToArray()).ToList();
        var metadatas = recordList.Select(r => new Dictionary<string, object>
        {
            { "text", r.Metadata.Text },
            { "description", r.Metadata.Description ?? string.Empty },
            { "additional_metadata", r.Metadata.AdditionalMetadata ?? string.Empty }
        }).ToList();

        // Validate or set expected dimension based on first embedding in the batch
        var firstEmbLen = embeddings.First().Length;
        if (tuple.ExpectedDimension.HasValue)
        {
            if (tuple.ExpectedDimension.Value != firstEmbLen)
            {
                throw new InvalidOperationException(
                    $"Embedding dimensionality mismatch for collection '{collectionName}' (id: '{collectionId}'). Expected {tuple.ExpectedDimension.Value}, got {firstEmbLen}.");
            }
        }
        else
        {
            _collectionNameToIdMap[collectionName] = (collectionId, firstEmbLen);
        }

        // Additional validation: ensure all embeddings in the batch have the same length
        if (embeddings.Any(e => e.Length != firstEmbLen))
        {
            throw new InvalidOperationException(
                $"Not all embeddings in the batch have the same dimensionality for collection '{collectionName}'. Expected {firstEmbLen}.");
        }

        await _chromaClient.UpsertEmbeddingsAsync(collectionId, ids, embeddings, metadatas, cancellationToken);

        foreach (var id in ids)
        {
            yield return id;
        }
    }


    public async Task<(MemoryRecord, double)?> GetNearestMatchAsync(string collectionName,
        ReadOnlyMemory<float> embedding, double minRelevanceScore = 0, bool withEmbedding = false,
        CancellationToken cancellationToken = default)
    {
        await foreach (var result in GetNearestMatchesAsync(collectionName, embedding, 1, minRelevanceScore,
                           withEmbedding, cancellationToken))
        {
            return result;
        }

        return null;
    }

    public async IAsyncEnumerable<(MemoryRecord, double)> GetNearestMatchesAsync(string collectionName,
        ReadOnlyMemory<float> embedding, int limit, double minRelevanceScore = 0, bool withEmbeddings = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!_collectionNameToIdMap.TryGetValue(collectionName, out var tuple))
        {
            throw new InvalidOperationException(
                $"Collection '{collectionName}' not found in map. Call CreateCollectionAsync first.");
        }

        var collectionIdValue = tuple.Id;
        var expectedDim = tuple.ExpectedDimension;

        // Validate query embedding dimension if known
        var queryLen = embedding.Length;
        if (expectedDim.HasValue && expectedDim.Value != queryLen)
        {
            throw new InvalidOperationException(
                $"Query embedding dimensionality mismatch for collection '{collectionName}' (id: '{collectionIdValue}'). Expected {expectedDim.Value}, got {queryLen}.");
        }

        ChromaClient.ChromaQueryResult queryResult;
        try
        {
            queryResult = await _chromaClient.QueryEmbeddingsAsync(collectionIdValue, embedding.ToArray(), limit, null,
                cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            // Re-throw with additional context to help diagnose a 400 from Chroma
            throw new HttpRequestException(
                $"Error querying Chroma collection '{collectionName}' (id: '{collectionIdValue}') with embedding length {queryLen}: {ex.Message}",
                ex);
        }

        // Debug logging: summary of the query result so we can see if Chroma returned matches
        try
        {
            var idsCount = queryResult?.Ids?.Count ?? 0;
            var topCount = (queryResult?.Ids?.FirstOrDefault()?.Count) ?? 0;
            var docsCount = queryResult?.Documents?.Count ?? 0;
            var distancesSummary = queryResult?.Distances != null && queryResult.Distances.Count > 0
                ? string.Join(", ", queryResult.Distances[0].Take(5).Select(d => d.ToString("F4")))
                : "none";
            var sampleDocs = queryResult?.Documents != null && queryResult.Documents.Count > 0
                ? string.Join(" | ",
                    queryResult.Documents[0].Take(3).Select(d =>
                        (d ?? string.Empty).Replace('\n', ' ').Trim()
                        .Substring(0, Math.Min(200, (d ?? string.Empty).Length))))
                : "none";

            // Use structured logging to keep things consistent with the rest of the app
            // (replace _logger with the proper logger instance if available in this class)
            _logger?.LogInformation(
                "Chroma query summary for collection {CollectionName} (id: {CollectionId}): idsCount={IdsCount}, topCount={TopCount}, docsCount={DocsCount}, distances={Distances}, sampleDocs={SampleDocs}",
                collectionName, collectionIdValue, idsCount, topCount, docsCount, distancesSummary, sampleDocs);
        }
        catch
        {
            // swallow logging errors — don't break retrieval flow
        }


        if (queryResult?.Ids == null || queryResult.Ids.Count == 0)
        {
            yield break;
        }

        for (int i = 0; i < queryResult.Ids[0].Count; i++)
        {
            var relevance = 1.0 - queryResult.Distances[0][i];
            if (relevance < minRelevanceScore) continue;

            // Prefer Documents if present, otherwise fall back to metadata["text"]
            string textValue = string.Empty;
            try
            {
                // Attempt documents first
                if (queryResult.Documents != null && queryResult.Documents.Count > 0 &&
                    !string.IsNullOrEmpty(queryResult.Documents[0][i]))
                {
                    textValue = queryResult.Documents[0][i] ?? string.Empty;
                }
                else if (queryResult.Metadatas != null && queryResult.Metadatas.Count > 0 &&
                         queryResult.Metadatas[0].Count > i)
                {
                    // metadata entries are dictionaries; attempt to extract "text" key safely
                    var metaDict = queryResult.Metadatas[0][i];
                    if (metaDict != null && metaDict.TryGetValue("text", out var txtObj) && txtObj != null)
                    {
                        textValue = txtObj.ToString() ?? string.Empty;
                    }
                }
            }
            catch
            {
                // ignore and fall back to empty string
            }

            var metadata = new MemoryRecordMetadata(
                isReference: false,
                id: queryResult.Ids[0][i],
                text: textValue,
                description: string.Empty,
                externalSourceName: null!,
                additionalMetadata: JsonSerializer.Serialize(queryResult.Metadatas?[0]?[i] ??
                                                             new Dictionary<string, object>())
            );

            yield return (new MemoryRecord(metadata, null, null), relevance);
        }
    }
}