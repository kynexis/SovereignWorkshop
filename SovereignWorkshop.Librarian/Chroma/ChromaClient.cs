using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace SovereignWorkshop.Librarian.Chroma;

public class ChromaClient : IChromaClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<ChromaClient> _logger;
    private const string Tenant = "default_tenant";
    private const string Database = "default_database";

    // Add JSON options to support case-insensitive property matching
    private readonly System.Text.Json.JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public ChromaClient(HttpClient httpClient, ILogger<ChromaClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Retrieve records by id or metadata filter from a collection.
    /// Calls POST /api/v2/tenants/{tenant}/databases/{database}/collections/{collection_id}/get
    /// </summary>
    public async Task<ChromaQueryResult> GetRecordsAsync(string collectionId, string[] ids, object? where = null,
        int? limit = null, CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            ids,
            where,
            limit,
            include = new[] { "documents", "metadatas", "distances" } // request these fields explicitly
        };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await _httpClient.PostAsync(
            $"/api/v2/tenants/{Tenant}/databases/{Database}/collections/{collectionId}/get", content,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("ChromaDB get failed: {ResponseBody}. CollectionId={CollectionId}", responseBody,
                collectionId);
            throw new HttpRequestException($"ChromaDB get failed: {response.StatusCode}. Response: {responseBody}");
        }

        var responseBodySuccess = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<ChromaQueryResult>(responseBodySuccess, _jsonOptions) ??
               new ChromaQueryResult();
    }

    public async Task<ChromaCollection> CreateCollectionAsync(string collectionName,
        CancellationToken cancellationToken = default)
    {
        // Default configuration: HNSW index using cosine space for semantic text embeddings.
        var payload = new
        {
            name = collectionName,
            // ensure the hnsw index uses cosine distance by default for semantic text
            configuration = new { hnsw = new { space = "cosine" } }
        };

        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await _httpClient.PostAsync($"/api/v2/tenants/{Tenant}/databases/{Database}/collections",
            content, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            // Collection already exists, so get its info
            var collections = await ListCollectionsAsync(cancellationToken);
            var existingCollection = collections.FirstOrDefault(c =>
                string.Equals(c.Name, collectionName, StringComparison.OrdinalIgnoreCase));
            return existingCollection ??
                   throw new InvalidOperationException("Could not retrieve info for existing collection.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"ChromaDB collection creation failed with status code {response.StatusCode}. Response: {errorContent}");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var collection = JsonSerializer.Deserialize<ChromaCollection>(json, _jsonOptions);
        return collection ??
               throw new InvalidOperationException("ChromaDB did not return a collection after creation.");
    }

    public async Task<ChromaCollection?> GetOrCreateCollectionAsync(string collectionName,
        CancellationToken cancellationToken = default)
    {
        // CreateCollectionAsync now returns a ChromaCollection object (existing or newly created).
        return await CreateCollectionAsync(collectionName, cancellationToken);
    }

    public async Task DeleteCollectionAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        var response =
            await _httpClient.DeleteAsync($"/api/v2/tenants/{Tenant}/databases/{Database}/collections/{collectionId}",
                cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<List<ChromaCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default)
    {
        var response = await _httpClient.GetAsync($"/api/v2/tenants/{Tenant}/databases/{Database}/collections",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<List<ChromaCollection>>(responseBody, _jsonOptions) ??
               new List<ChromaCollection>();
    }

    async Task<List<ChromaCollection>> IChromaClient.ListCollectionsAsync(CancellationToken cancellationToken)
        => await ListCollectionsAsync(cancellationToken).ConfigureAwait(false);

    async Task<ChromaCollection?> IChromaClient.GetOrCreateCollectionAsync(string collectionName,
        CancellationToken cancellationToken)
        => await GetOrCreateCollectionAsync(collectionName, cancellationToken).ConfigureAwait(false);

    async Task IChromaClient.UpsertEmbeddingsAsync(string collectionId, string[] ids, IReadOnlyList<float[]> embeddings,
        IReadOnlyList<Dictionary<string, object>> metadatas, CancellationToken cancellationToken)
        => await UpsertEmbeddingsAsync(collectionId, ids, embeddings, metadatas, cancellationToken)
            .ConfigureAwait(false);

    async Task<ChromaQueryResult> IChromaClient.GetRecordsAsync(string collectionId, string[] ids, object? where,
        int? limit, CancellationToken cancellationToken)
        => await GetRecordsAsync(collectionId, ids, where, limit, cancellationToken).ConfigureAwait(false);

    async Task IChromaClient.DeleteCollectionAsync(string collectionId, CancellationToken cancellationToken)
        => await DeleteCollectionAsync(collectionId, cancellationToken).ConfigureAwait(false);

    public async Task UpsertEmbeddingsAsync(string collectionId, string[] ids, IReadOnlyList<float[]> embeddings,
        IReadOnlyList<Dictionary<string, object>> metadatas, CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            ids,
            embeddings,
            metadatas
        };

        var json = JsonSerializer.Serialize(payload);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await _httpClient.PostAsync(
            $"/api/v2/tenants/default_tenant/databases/default_database/collections/{collectionId}/upsert", content,
            cancellationToken);

        // Always read and log the response body at Debug level to aid diagnosis when vectors aren't found later.
        var respBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _logger.LogDebug("ChromaDB upsert response (collection={CollectionId}, ids={Count}): {Resp}", collectionId,
                ids?.Length ?? 0, respBody);
        }
        catch
        {
            // ignore logging failures
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorContent = respBody;
            throw new HttpRequestException(
                $"ChromaDB upsert failed with status code {response.StatusCode}. Response: {errorContent}");
        }
    }

    public async Task<ChromaQueryResult> QueryEmbeddingsAsync(string collectionId, float[] queryEmbedding, int nResults,
        object? where = null, CancellationToken cancellationToken = default)
    {
        var payload = new { query_embeddings = new[] { queryEmbedding }, n_results = nResults, where };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await _httpClient.PostAsync(
            $"/api/v2/tenants/{Tenant}/databases/{Database}/collections/{collectionId}/query", content,
            cancellationToken);

        // improved error handling: include response body when non-success
        if (!response.IsSuccessStatusCode)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var msg = $"ChromaDB query failed with status code {response.StatusCode}.";
            // Use structured logging so any braces in the response body do not break formatting.
            _logger.LogError(
                "ChromaDB query failed: {ResponseBody}. {Msg} CollectionId={CollectionId} QueryEmbeddingLen={Len}",
                responseBody, msg, collectionId, queryEmbedding?.Length ?? 0);
            throw new HttpRequestException($"{msg} Response: {responseBody}");
        }


        var responseBodySuccess = await response.Content.ReadAsStringAsync(cancellationToken);

        // Debug log the full response body so callers can inspect whether distances/documents/metadatas were returned.
        // This helps diagnose empty Distances lists returned by some Chroma builds or when 'include' wasn't requested.
        try
        {
            _logger.LogDebug("ChromaDB query response (collection={CollectionId}, qlen={Len}): {Resp}", collectionId,
                queryEmbedding?.Length ?? 0, responseBodySuccess);
        }
        catch
        {
            // ignore logging failures
        }

        return JsonSerializer.Deserialize<ChromaQueryResult>(responseBodySuccess, _jsonOptions) ??
               new ChromaQueryResult();
    }


    public class ChromaCollection
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        // Some Chroma instances may return null for dimension on existing collections;
        // use nullable int to avoid deserialization errors when dimension == null.
        public int? Dimension { get; set; }
    }

    public class ChromaQueryResult
    {
        public List<List<string>> Ids { get; set; } = new();
        public List<List<string>> Documents { get; set; } = new();
        public List<List<Dictionary<string, object>>> Metadatas { get; set; } = new();
        public List<List<double>> Distances { get; set; } = new();
    }
}