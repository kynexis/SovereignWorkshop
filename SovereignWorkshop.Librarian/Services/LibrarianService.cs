using System.Collections.Concurrent;
using System.Text.Json;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;

namespace SovereignWorkshop.Librarian.Services
{
    public class LibrarianService : ILibrarianService
    {
        private readonly ChromaClient _chroma;
        private readonly ILogger<LibrarianService> _logger;
        private readonly IIntakeQueue _intakeQueue;
        private readonly IEmbeddingProvider _embeddingProvider;
        private readonly IConfiguration _configuration;
        private readonly LibrarianRepository _repo;
        private readonly IChunker _chunker;
        private readonly int _layer1ChunkCheckLimit;
        // In-memory cache for collectionName -> collectionId (UUID). Avoids repeated GetOrCreate calls.
        private readonly ConcurrentDictionary<string, string> _collectionIdCache = 
            new(StringComparer.OrdinalIgnoreCase);

        // Recent intake decisions (kept in-memory for diagnostics)
        private readonly ConcurrentQueue<string> _recentIntakeDecisions = new();
        private const int RecentIntakeHistoryLimit = 200;

        // Configurable defaults read from IConfiguration
        private readonly int _queryTopK;
        private readonly double _minRelevance;
        private readonly int _retryCount;
        private readonly int _baseBackoffMs;
        private readonly int _embeddingBatchSize;
        private readonly string _defaultCollectionName;
        private readonly IDecisionQueue _decisionQueue;
        private readonly double _decisionMargin;

        public LibrarianService(ChromaClient chroma, IEmbeddingProvider embeddingProvider,
            ILogger<LibrarianService> logger, IConfiguration configuration,
            LibrarianRepository repo, IIntakeQueue intakeQueue, IChunker chunker, IDecisionQueue decisionQueue)
        {
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _repo = repo ?? throw new ArgumentNullException(nameof(repo));
            _intakeQueue = intakeQueue ?? throw new ArgumentNullException(nameof(intakeQueue));
            _chunker = chunker ?? throw new ArgumentNullException(nameof(chunker));
            _decisionQueue = decisionQueue ?? throw new ArgumentNullException(nameof(decisionQueue));

            // Read tuning values from configuration with sensible fallbacks
            _queryTopK = _configuration.GetValue<int?>("Librarian:IntakeTopK") ?? 10;
            // TODO: Change naming convention MinRelevanceScore -> MinSimilarityScore
            _minRelevance = _configuration.GetValue<double?>("Codex:MinRelevanceScore") ?? 0.75;
            _decisionMargin = _configuration.GetValue<double?>("Librarian:DecisionMargin") ?? 0.05;
            _retryCount = _configuration.GetValue<int?>("Librarian:RetryCount") ?? 3;
            _baseBackoffMs = _configuration.GetValue<int?>("Librarian:BaseBackoffMs") ?? 200;
            _embeddingBatchSize = _configuration.GetValue<int?>("Librarian:EmbeddingBatchSize") ?? 100;
            _layer1ChunkCheckLimit = _configuration.GetValue<int?>("Librarian:Layer1ChunkCheckLimit") ?? 10;
            _defaultCollectionName = _configuration.GetValue<string?>("Librarian:DefaultCollectionName") ?? "DefaultCollection";
        }
        
        /// <summary>
        /// Warm the in-memory collection id cache by listing collections from Chroma and recording their ids.
        /// Safe to call at startup; logs warnings on failure.
        /// </summary>
        public async Task WarmCollectionCacheAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                _logger.LogInformation("Warming Chroma collection cache from server...");
                var collections = await _chroma.ListCollectionsAsync(cancellationToken).ConfigureAwait(false);
                if (collections == null || collections.Count == 0)
                {
                    _logger.LogInformation("No Chroma collections found while warming cache.");
                    return;
                }

                foreach (var c in collections)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Id)) continue;
                        _collectionIdCache[c.Name] = c.Id;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to cache collection {CollectionName}", c?.Name);
                    }
                }

                _logger.LogInformation("Warmed Chroma collection cache with {Count} entries.", _collectionIdCache.Count);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to warm Chroma collection cache at startup; continuing without pre-warmed cache.");
            }
        }
        
        // Public admin method to re-chunk & embed a specific RevelationItem immediately.
        public async Task RechunkRevelationAsync(Guid revelationItemId, CancellationToken cancellationToken = default)
        {
            var rev = await _repo.GetRevelationItemAsync(revelationItemId, cancellationToken).ConfigureAwait(false);
            if (rev == null)
            {
                _logger.LogWarning("RechunkRevelationAsync: RevelationItem {Id} not found.", revelationItemId);
                return;
            }

            var collectionName = rev.Part?.Book?.Title ?? "Imported";
            var candidates = _chunker.Chunk(rev.CanonicalText ?? string.Empty, collectionName, rev.Part?.Book?.Id, rev.PartId).ToList();
            if (!candidates.Any())
            {
                _logger.LogInformation("RechunkRevelationAsync: no chunks produced for RevelationItem {Id}.", revelationItemId);
                return;
            }

            // Map ChunkCandidate -> Data.Chunk entities
            var chunks = candidates.Select(c => new Data.Chunk
            {
                Id = c.Id,
                RevelationItemId = rev.Id,
                PartId = rev.PartId,
                BookId = rev.Part?.Book?.Id,
                CollectionName = c.CollectionName,
                ChunkType = c.ChunkType,
                SequenceInParent = c.SequenceInParent,
                Text = c.Text,
                Title = c.Title,
                SourceHash = c.SourceHash,
                Version = 1,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            }).ToList();

            // Persist chunks
            var persisted = await _repo.AddChunksAsync(chunks, cancellationToken).ConfigureAwait(false);

            // Batch-embed and upsert to Chroma
            await UpsertChunksToChromaAsync(persisted, cancellationToken).ConfigureAwait(false);
        }

        // Returns the embeddings generated for the chunks (one float[] per chunk in same order).
        private async Task<List<float[]>> UpsertChunksToChromaAsync(IEnumerable<Data.Chunk> chunks,
            CancellationToken cancellationToken)
        {
            var list = chunks.ToList();
            if (!list.Any()) return new List<float[]>();

            var collectedEmbeddings = new List<float[]>();
            for (int i = 0; i < list.Count; i += _embeddingBatchSize)
            {
                var batch = list.Skip(i).Take(_embeddingBatchSize).ToList();
                var texts = batch.Select(b => b.Text ?? string.Empty).ToArray();

                IReadOnlyList<ReadOnlyMemory<float>> embeddings;
                try
                {
                    embeddings = await _embeddingProvider
                        .GenerateEmbeddingsAsync(texts, EmbeddingType.Document, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "UpsertChunksToChromaAsync: embedding generation failed for batch starting at index {Index}",
                        i);
                    continue;
                }

                if (embeddings == null || embeddings.Count == 0)
                {
                    _logger.LogWarning(
                        "UpsertChunksToChromaAsync: no embeddings returned for batch starting at index {Index}", i);
                    continue;
                }

                // collect embeddings (converted to float[]) in same order as batch
                foreach (var e in embeddings)
                {
                    collectedEmbeddings.Add(e.ToArray());
                }

                // Prepare arrays for Chroma upsert
                var ids = batch.Select(b => b.Id.ToString()).ToArray();
                var vecs = embeddings.Select(e => e.ToArray()).ToArray();
                var metadatas = batch.Select(b => new Dictionary<string, object>
                {
                    { "chunkId", b.Id.ToString() },
                    { "revelationItemId", b.RevelationItemId?.ToString() ?? string.Empty },
                    { "partId", b.PartId?.ToString() ?? string.Empty },
                    { "bookId", b.BookId?.ToString() ?? string.Empty },
                    { "collectionName", b.CollectionName ?? string.Empty },
                    { "chunkType", b.ChunkType ?? string.Empty },
                    { "title", b.Title ?? string.Empty },
                    { "sourceHash", b.SourceHash ?? string.Empty },
                    { "version", b.Version },
                    { "timestampUtc", DateTime.UtcNow },
                    { "text", b.Text ?? string.Empty }
                }).ToArray();

                try
                {
                    // Resolve the Chroma collection id (UUID) using in-memory cache to avoid repeated GetOrCreate calls.
                    var collectionName = batch.FirstOrDefault()?.CollectionName ?? _defaultCollectionName;
                    if (!_collectionIdCache.TryGetValue(collectionName, out var collectionId))
                    {
                        var chromaCollection = await _chroma
                            .GetOrCreateCollectionAsync(collectionName, cancellationToken).ConfigureAwait(false);
                        collectionId = chromaCollection?.Id;
                        if (string.IsNullOrWhiteSpace(collectionId))
                        {
                            throw new InvalidOperationException(
                                $"UpsertChunksToChromaAsync: failed to resolve Chroma collection id for '{collectionName}'.");
                        }

                        // cache for future batches in this process lifetime
                        _collectionIdCache[collectionName] = collectionId;
                    }

                    await _chroma.UpsertEmbeddingsAsync(collectionId, ids, vecs, metadatas, cancellationToken)
                        .ConfigureAwait(false);

                    _logger.LogInformation(
                        "UpsertChunksToChromaAsync: upserted {Count} chunks into collection {CollectionName} (CollectionId={CollectionId})",
                        batch.Count, collectionName, collectionId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "UpsertChunksToChromaAsync: Chroma upsert failed for batch starting at index {Index}", i);
                }
            }

            // return the embeddings we generated for all chunks (order aligned with input "chunks" list)
            return collectedEmbeddings;
        }

        public async Task<RetrieveResponse> RetrieveAsync(RetrieveRequest request,
            CancellationToken cancellationToken = default)
        {
            var response = new RetrieveResponse();
            try
            {
                if (string.IsNullOrWhiteSpace(request.CollectionName))
                {
                    _logger.LogDebug("Retrieve called without collection name; returning empty response for now.");
                    return response;
                }

                // Resolve the collection (ensure it exists) and use its id for querying
                var collection = await _chroma.GetOrCreateCollectionAsync(request.CollectionName, cancellationToken)
                    .ConfigureAwait(false);
                if (collection == null || string.IsNullOrWhiteSpace(collection.Id))
                {
                    _logger.LogWarning("Retrieve: could not resolve Chroma collection for '{CollectionName}'",
                        request.CollectionName);
                    return response;
                }

                // Record canonical collection name in response
                response.CollectionName = collection.Name ?? request.CollectionName;

                // Use embedding provider to create query embedding
                var generated = await _embeddingProvider
                    .GenerateEmbeddingsAsync(new[] { request.Query ?? string.Empty }, EmbeddingType.Query,
                        cancellationToken).ConfigureAwait(false);
                var queryVec = generated?.FirstOrDefault().ToArray() ?? Array.Empty<float>();

                if (queryVec.Length == 0)
                {
                    _logger.LogWarning(
                        "Retrieve: embedding provider returned empty embedding; returning empty response.");
                    return response;
                }

                var queryResult =
                    await _chroma.QueryEmbeddingsAsync(collection.Id, queryVec, request.TopK, null, cancellationToken);

                // Debug: log a short summary about what Chroma returned so we can inspect documents vs metadatas
                _logger.LogDebug(
                    "Retrieve: Chroma query result summary for collection {CollectionId}: idsCount={IdsCount}, docsCount={DocsCount}, metadatasCount={MetasCount}",
                    collection.Id,
                    queryResult?.Ids?.Count ?? 0,
                    queryResult?.Documents?.Count ?? 0,
                    queryResult?.Metadatas?.Count ?? 0);

                if (queryResult != null)
                {
                    // Prefer Documents if they contain text; fallback to metadata["text"] if documents are empty or missing.
                    var docsList = new List<string>();
                    var docs = queryResult.Documents != null && queryResult.Documents.Count > 0
                        ? queryResult.Documents[0]
                        : null;
                    var metas = queryResult.Metadatas != null && queryResult.Metadatas.Count > 0
                        ? queryResult.Metadatas[0]
                        : null;

                    // Determine count to iterate
                    var count = docs?.Count ?? metas?.Count ?? 0;
                    for (int i = 0; i < count; i++)
                    {
                        string outText = string.Empty;

                        // Try Documents first
                        if (docs != null && i < docs.Count && !string.IsNullOrWhiteSpace(docs[i]))
                        {
                            outText = docs[i] ?? string.Empty;
                        }
                        else if (metas != null && i < metas.Count &&
                                 metas[i] is IDictionary<string, object> metaDict)
                        {
                            // Attempt to extract "text" key from metadata dictionary
                            if (metaDict.TryGetValue("text", out var txtObj) && txtObj != null)
                            {
                                outText = txtObj.ToString() ?? string.Empty;
                            }
                            else
                            {
                                // Fallback: try to stringify the metadata entry
                                outText = JsonSerializer.Serialize(metaDict);
                            }
                        }
                        else
                        {
                            // as last resort, try to use any doc string (may be null/empty)
                            outText = (docs != null && i < docs.Count) ? (docs[i] ?? string.Empty) : string.Empty;
                        }

                        response.Contexts.Add(outText);
                    }
                }

                // Trim, remove empty entries and dedupe before returning to caller
                response.Contexts = response.Contexts
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Select(c => c.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during Librarian.RetrieveAsync");
            }

            return response;
        }

        public async Task EnqueueIntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            try
            {
                await _intakeQueue.Writer.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("EnqueueIntakeAsync cancelled while writing to queue.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enqueue intake request.");
                throw;
            }
        }

        // Record intake decisions in a bounded in-memory queue for diagnostics
        private void RecordIntakeDecision(string message)
        {
            try
            {
                _recentIntakeDecisions.Enqueue($"{DateTime.UtcNow:O} {message}");
                while (_recentIntakeDecisions.Count > RecentIntakeHistoryLimit &&
                       _recentIntakeDecisions.TryDequeue(out _))
                {
                    /* drop oldest */
                }
            }
            catch
            {
                // ignore diagnostics failures
            }
        }

        // Expose read-only snapshot for diagnostics callers
        public List<string> GetRecentIntakeDecisions()
        {
            return _recentIntakeDecisions.ToList();
        }

        public async Task ProcessQueueAsync(CancellationToken cancellationToken)
        {
            await foreach (var item in _intakeQueue.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    // Defensive: ensure the queued item is non-null and log useful diagnostics early.
                    if (item == null)
                    {
                        _logger.LogWarning("ProcessQueueAsync: dequeued a null IntakeRequest; skipping.");
                        continue;
                    }

                    _logger.LogDebug("ProcessQueueAsync: dequeued item. CollectionName='{CollectionName}', SourceId='{SourceId}', SummaryCandidateLength={SumLen}",
                        item.CollectionName ?? "<null>",
                        item.SourceId ?? "<null>",
                        item.SummaryCandidate?.Length ?? 0);

                    _logger.LogInformation("Processing intake item for collection {Collection}", item.CollectionName);

                    // If a SourceId is present and it looks like a GUID, prefer loading canonical text from DB.
                    string canonicalText = item.SummaryCandidate ?? string.Empty;
                    RevelationItem? rev = null;
                    if (!string.IsNullOrWhiteSpace(item.SourceId) && Guid.TryParse(item.SourceId, out var canonicalId))
                    {
                        try
                        {
                            rev = await _repo.GetRevelationItemAsync(canonicalId, cancellationToken).ConfigureAwait(false);
                            if (rev != null && !string.IsNullOrWhiteSpace(rev.CanonicalText))
                            {
                                canonicalText = rev.CanonicalText;
                                _logger.LogDebug("ProcessQueueAsync: loaded canonical text for RevelationItem {Id}", canonicalId);
                            }
                            else
                            {
                                _logger.LogWarning("ProcessQueueAsync: RevelationItem {Id} exists but has no canonical text; falling back to SummaryCandidate.", canonicalId);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "ProcessQueueAsync: failed to load RevelationItem {Id}; falling back to SummaryCandidate.", canonicalId);
                        }
                    }

                    // If we have a RevelationItem and canonical text, chunk & persist chunks before embedding/upsert
                    var chunksUpserted = false; // <-- track whether we've created/upserted chunks for this item
                    if (rev != null && !string.IsNullOrWhiteSpace(canonicalText))
                    {
                        try
                        {
                            var collectionName = item.CollectionName ?? rev.Part?.Book?.Title ?? "Imported";
                            var candidates = _chunker
                                .Chunk(canonicalText, collectionName, rev.Part?.Book?.Id, rev.PartId).ToList();
                            if (candidates.Any())
                            {
                                var chunks = candidates.Select(c => new Data.Chunk
                                {
                                    Id = c.Id,
                                    RevelationItemId = rev.Id,
                                    PartId = rev.PartId,
                                    BookId = rev.Part?.Book?.Id,
                                    CollectionName = c.CollectionName,
                                    ChunkType = c.ChunkType,
                                    SequenceInParent = c.SequenceInParent,
                                    Text = c.Text,
                                    Title = c.Title,
                                    SourceHash = c.SourceHash,
                                    Version = 1,
                                    CreatedUtc = DateTime.UtcNow,
                                    UpdatedUtc = DateTime.UtcNow
                                }).ToList();

                                var persisted = await _repo.AddChunksAsync(chunks, cancellationToken)
                                    .ConfigureAwait(false);
                                RecordIntakeDecision(
                                    $"Intake processing: created {persisted.Count} chunks for RevelationItem {rev.Id}");

                                // Upsert chunks into Chroma in batches and capture the embeddings returned by the upsert helper.
                                var persistedEmbeddings = await UpsertChunksToChromaAsync(persisted, cancellationToken)
                                    .ConfigureAwait(false);

                                // Mark that we upserted chunk-level vectors — later canonical upsert should be skipped.
                                chunksUpserted = persisted.Count > 0;

                                // --- NEW: Run Layer 1 relevance checks at chunk level for each persisted chunk ---
                                try
                                {
                                    var targetCollectionName =
                                        persisted.First().CollectionName ?? _defaultCollectionName;
                                    var collection = await _chroma
                                        .GetOrCreateCollectionAsync(targetCollectionName, cancellationToken)
                                        .ConfigureAwait(false);
                                    var collectionId = collection?.Id;

                                    if (!string.IsNullOrWhiteSpace(collectionId))
                                    {
                                        // For each persisted chunk, use the embedding we just generated (persistedEmbeddings)
                                        var chunksToCheck = Math.Min(persisted.Count, _layer1ChunkCheckLimit);
                                        for (int idx = 0; idx < chunksToCheck; idx++)
                                        {
                                            cancellationToken.ThrowIfCancellationRequested();
                                            var chunk = persisted[idx];
                                            var chunkEmb = (idx < persistedEmbeddings.Count)
                                                ? persistedEmbeddings[idx]
                                                : null;
                                            if (chunkEmb == null) continue;

                                            // Query Chroma for top neighbors (same as before)
                                            ChromaClient.ChromaQueryResult? qres = null;
                                            try
                                            {
                                                qres = await _chroma.QueryEmbeddingsAsync(collectionId, chunkEmb,
                                                    _queryTopK, null, cancellationToken).ConfigureAwait(false);
                                            }
                                            catch (Exception qex)
                                            {
                                                _logger.LogWarning(qex,
                                                    "Layer1: Chroma query failed for chunk {ChunkId} in collection {Collection}",
                                                    chunk.Id, targetCollectionName);
                                                continue;
                                            }

                                            double maxRel = 0.0;
                                            // If Chroma returned neighbor metadata with text, compute similarity by re-embedding those neighbor texts
                                            if (qres?.Metadatas != null && qres.Metadatas.Count > 0 &&
                                                qres.Metadatas[0].Count > 0)
                                            {
                                                var neighborTexts = new List<string>();
                                                foreach (var md in qres.Metadatas[0])
                                                {
                                                    if (md is IDictionary<string, object> dict &&
                                                        dict.TryGetValue("text", out var t) && t != null)
                                                    {
                                                        neighborTexts.Add(t.ToString() ?? string.Empty);
                                                    }

                                                    // stop at _queryTopK entries
                                                    if (neighborTexts.Count >= _queryTopK) break;
                                                }

                                                if (neighborTexts.Count > 0)
                                                {
                                                    var neighborEmbeds = await _embeddingProvider
                                                        .GenerateEmbeddingsAsync(neighborTexts.ToArray(),
                                                            EmbeddingType.Query, cancellationToken)
                                                        .ConfigureAwait(false);
                                                    if (neighborEmbeds != null && neighborEmbeds.Count > 0)
                                                    {
                                                        // compute cosine similarity between chunkEmb and each neighbor embedding
                                                        for (int n = 0; n < neighborEmbeds.Count; n++)
                                                        {
                                                            var nb = neighborEmbeds[n].ToArray();
                                                            // cosine similarity
                                                            double dot = 0, na = 0, nbNorm = 0;
                                                            for (int k = 0; k < chunkEmb.Length && k < nb.Length; k++)
                                                            {
                                                                dot += (double)chunkEmb[k] * nb[k];
                                                                na += (double)chunkEmb[k] * chunkEmb[k];
                                                                nbNorm += (double)nb[k] * nb[k];
                                                            }

                                                            var denom = Math.Sqrt(na) * Math.Sqrt(nbNorm);
                                                            var cosine = denom > 0 ? dot / denom : 0.0;
                                                            if (cosine > maxRel) maxRel = cosine;
                                                        }
                                                    }
                                                }
                                            }

                                            // If no neighbor text available (older upserts), fall back to distance heuristic as a last resort
                                            if (maxRel <= 0.0 && qres?.Distances != null && qres.Distances.Count > 0 &&
                                                qres.Distances[0].Count > 0)
                                            {
                                                var dists = qres.Distances[0].ToArray();
                                                var maxDist = dists.Max();
                                                double[] relevances;
                                                if (maxDist > 0.5) relevances = dists.Select(d => (double)d).ToArray();
                                                else relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                                maxRel = relevances.Max();
                                            }

                                            // Decision: apply threshold/margin using maxRel (cosine)
                                            var threshold = _minRelevance;
                                            var lowerBound = Math.Max(0.0, threshold - _decisionMargin);
                                            if (maxRel >= threshold)
                                            {
                                                var skipMsg =
                                                    $"Layer1 chunk-skip: chunk {chunk.Id} (rev {rev.Id}) is similar (maxRel={maxRel:F3}) in collection {targetCollectionName}; skipping further action.";
                                                _logger.LogInformation(skipMsg);
                                                RecordIntakeDecision(skipMsg);
                                                continue;
                                            }
                                            else if (maxRel >= lowerBound && maxRel < threshold)
                                            {
                                                if (rev != null && rev.Id != Guid.Empty)
                                                {
                                                    // Enqueue a DecisionRequest for this RevelationItem and include the chunk id that triggered the borderline decision.
                                                    var dr = new DecisionRequest(rev.Id,
                                                        rev.CanonicalText ?? string.Empty,
                                                        targetCollectionName ?? _defaultCollectionName,
                                                        chunk.Id);
                                                    await _decisionQueue.Writer.WriteAsync(dr, cancellationToken)
                                                        .ConfigureAwait(false);
                                                    _logger.LogInformation(
                                                        "Layer1 chunk-borderline: enqueued Layer2 decision for RevelationItem {RevId} (chunk {ChunkId}, maxRel={Max:F3})",
                                                        rev.Id, chunk.Id, maxRel);
                                                    RecordIntakeDecision(
                                                        $"Enqueued Layer2 decision for {rev.Id} from chunk {chunk.Id} (maxRel={maxRel:F3})");
                                                }

                                                continue;
                                            }
                                            else
                                            {
                                                _logger.LogDebug(
                                                    "Layer1 chunk-accept: chunk {ChunkId} (rev {RevId}) accepted (maxRel={Max:F3}).",
                                                    chunk.Id, rev?.Id, maxRel);
                                            }
                                        }
                                    }
                                }
                                catch (Exception exLayer1)
                                {
                                    _logger.LogError(exLayer1,
                                        "Layer1 chunk-level processing failed for RevelationItem {RevId}", rev.Id);
                                }
                                // --- END Layer1 chunk-level checks ---
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "ProcessQueueAsync: chunking or upsert failed for RevelationItem {Id}",
                                rev.Id);
                        }
                    }

                    // 1) Generate document embedding for the (possibly DB-sourced) canonicalText
                    // If chunks were created & upserted above, SKIP the single canonical upsert to avoid duplicate records.
                    if (chunksUpserted)
                    {
                        _logger.LogDebug("Skipping canonical single-item upsert because chunk-level upserts were performed for RevelationItem {Id}", rev?.Id);
                        // continue processing next intake item — do not run the single-document upsert below.
                        continue;
                    }

                    var embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(
                        new[] { canonicalText ?? string.Empty },
                        EmbeddingType.Document,
                        cancellationToken).ConfigureAwait(false);

                    var vec = embeddings?.FirstOrDefault().ToArray() ?? Array.Empty<float>();

                    if (vec.Length == 0)
                    {
                        _logger.LogWarning("Intake processing: no embedding generated for item with SourceId={SourceId}; skipping.", item.SourceId);
                        continue;
                    }

                    // --- DEBUG LOGGING: vector diagnostics (norm + first few values) ---
                    try
                    {
                        double norm = 0;
                        foreach (var v in vec) norm += (double)v * v;
                        norm = Math.Sqrt(norm);
                        var preview = string.Join(",", vec.Take(8).Select(f => f.ToString("F6")));
                        _logger.LogDebug("Embedding debug: SourceId={SourceId}, vecLen={Len}, norm={Norm:F6}, preview=[{Preview}]",
                            item.SourceId, vec.Length, norm, preview);
                    }
                    catch (Exception dbgEx)
                    {
                        _logger.LogDebug(dbgEx, "Embedding debug failed for SourceId={SourceId}", item.SourceId);
                    }
                    // --- END DEBUG LOGGING ---

                    if (string.IsNullOrWhiteSpace(item.CollectionName))
                    {
                        _logger.LogWarning("Intake processing: no collection name specified for SourceId={SourceId}; skipping upsert.", item.SourceId);
                        continue;
                    }

                    int attempt = 0;
                    while (true)
                    {
                        attempt++;
                        try
                        {
                            // Ensure collection exists and get its id
                            var collection = await _chroma.GetOrCreateCollectionAsync(item.CollectionName, cancellationToken).ConfigureAwait(false);
                            if (collection == null || string.IsNullOrWhiteSpace(collection.Id))
                            {
                                _logger.LogWarning("Intake processing: could not get or create Chroma collection '{CollectionName}'.", item.CollectionName);
                                break;
                            }

                            var collectionId = collection.Id;

                            // Query top-K nearest neighbors (use configured TopK)
                            var usedTopK = _queryTopK;
                            ChromaClient.ChromaQueryResult? queryResult = null;
                            try
                            {
                                queryResult = await _chroma.QueryEmbeddingsAsync(collectionId, vec, usedTopK, null, cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception qex)
                            {
                                _logger.LogWarning(qex, "Intake processing: Chroma query failed for collection {CollectionId} on attempt {Attempt}.", collectionId, attempt);
                                throw;
                            }
                            
                            // Debug: log raw distances and top result metadata text for inspection
                            try
                            {
                                if (queryResult?.Metadatas != null && queryResult.Metadatas.Count > 0 && queryResult.Metadatas[0].Count > 0)
                                {
                                    // Attempt to stringify metadata for the top-1 result if available
                                    var meta0 = queryResult.Metadatas[0][0];
                                    string metaText = meta0 is IDictionary<string, object> md && md.TryGetValue("text", out var t) ? (t?.ToString() ?? "") : JsonSerializer.Serialize(meta0);
                                    _logger.LogDebug("Chroma debug: Top metadata text (idx0) for collection {Collection}: {MetaPreview}", item.CollectionName, metaText.Length > 300 ? metaText.Substring(0, 300) + "..." : metaText);
                                }
                            }
                            catch (Exception dbgEx)
                            {
                                _logger.LogDebug(dbgEx, "Chroma metadata debug failed for collection {Collection}", item.CollectionName);
                            }
                            // End debug logging

                            // Compute max relevance across returned distances (handle whether Chroma returned
                            // distances or similarities).
                            double maxRelevance = 0.0;
                            if (queryResult?.Distances != null && queryResult.Distances.Count > 0 && queryResult.Distances[0].Count > 0)
                            {
                                var dists = queryResult.Distances[0].ToArray();
                                // Log raw distances for debugging
                                _logger.LogDebug("Chroma debug: raw distances for collection {Collection}: {DistancesRaw}", item.CollectionName, string.Join(",", dists.Select(d => d.ToString("F6"))));

                                // Heuristic: if distances look like "similarities" (values high near 1.0),
                                // use them directly as relevance. Otherwise treat as distances and compute 1 - d.
                                // Choose "similarities" when max distance value is > 0.5 (typical similarity range).
                                var maxDist = dists.Max();
                                double[] relevances;
                                if (maxDist > 0.5)
                                {
                                    // Chroma returned similarities (higher is more similar)
                                    relevances = dists.Select(d => (double)d).ToArray();
                                    _logger.LogDebug("Chroma debug: interpreting returned numbers as similarities (max={Max})", maxDist);
                                }
                                else
                                {
                                    // Chroma returned distances (lower = more similar), convert to relevance
                                    relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                    _logger.LogDebug("Chroma debug: interpreting returned numbers as distances (max={Max}); converting with 1.0 - distance", maxDist);
                                }

                                maxRelevance = relevances.Max();
                                _logger.LogDebug("Chroma query distances for collection {Collection}: {Distances}. Computed relevances: {Relevances}. MaxRelevance={Max}",
                                    item.CollectionName, string.Join(",", dists.Select(d => d.ToString("F6"))),
                                    string.Join(",", relevances.Select(r => r.ToString("F6"))),
                                    maxRelevance);
                            }
                            else
                            {
                                _logger.LogDebug("Chroma query returned no distances for collection {Collection}.", item.CollectionName);
                            }

                            // Decide threshold from configuration
                            var threshold = _minRelevance;
                            // Only call Layer2 when the maxRelevance is below the strict threshold but within the margin.
                            // This implements: call LLM if (threshold - margin) <= maxRelevance < threshold
                            var lowerBound = Math.Max(0.0, threshold - _decisionMargin);
                            if (maxRelevance >= threshold)
                            {
                                var skipMsg =
                                    $"Intake processing: candidate (SourceId={item.SourceId}) is similar (maxRelevance={maxRelevance:F3}) to existing content in collection {item.CollectionName}; skipping upsert.";
                                _logger.LogInformation(skipMsg);
                                RecordIntakeDecision(skipMsg);
                                break;
                            }
                            else if (maxRelevance >= lowerBound && maxRelevance < threshold)
                            {
                                // Ambiguous / near-threshold — enqueue for Layer2 LLM decision (lenient policy).
                                if (Guid.TryParse(item.SourceId, out var sId))
                                {
                                    var decisionReq = new DecisionRequest(sId, canonicalText ?? string.Empty,
                                        item.CollectionName);
                                    await _decisionQueue.Writer.WriteAsync(decisionReq, cancellationToken)
                                        .ConfigureAwait(false);
                                    _logger.LogInformation(
                                        "Enqueued Layer2 decision for borderline RevelationItem {Id} (maxRelevance={Max:F3}, threshold={Thresh:F3}, margin={Margin:F3})",
                                        sId, maxRelevance, threshold, _decisionMargin);
                                    RecordIntakeDecision(
                                        $"Enqueued Layer2 decision for {sId} maxRelevance={maxRelevance:F3}");
                                }

                                // Continue to next attempt/loop (we do not upsert since we're deferring to LLM)
                                break;
                            }

                            // Build metadata with canonical text (not request.SummaryCandidate), include sourceId for traceability
                            var id = !string.IsNullOrWhiteSpace(item.SourceId)
                                ? item.SourceId
                                : Guid.NewGuid().ToString();
                            var metadatas = new[]
                            {
                                new Dictionary<string, object>
                                {
                                    { "text", canonicalText ?? string.Empty },
                                    { "sourceId", item.SourceId ?? string.Empty },
                                    { "timestampUtc", DateTime.UtcNow }
                                }
                            };

                            await _chroma.UpsertEmbeddingsAsync(collectionId, new[] { id }, new[] { vec }, metadatas,
                                cancellationToken).ConfigureAwait(false);

                            var upsertMsg =
                                $"Intake processing: upserted embedding id={id} into collection {item.CollectionName}";
                            _logger.LogInformation(upsertMsg);
                            RecordIntakeDecision(upsertMsg);

                            // After a successful upsert, optionally also enqueue for Layer 2 reasoning if you'd like LLM review of accepted items.
                            if (Guid.TryParse(item.SourceId, out var newSId))
                            {
                                // Enqueue for asynchronous LLM review (lenient: optional)
                                var decisionReq2 = new DecisionRequest(newSId, canonicalText ?? string.Empty,
                                    item.CollectionName);
                                _ = _decisionQueue.Writer.WriteAsync(decisionReq2,
                                    CancellationToken.None); // fire-and-forget enqueue (non-blocking)
                                _logger.LogDebug(
                                    "Optionally enqueued Layer2 decision for newly upserted RevelationItem {Id}",
                                    newSId);
                            }

                            break; // success
                        }
                        catch (OperationCanceledException)
                        {
                            _logger.LogInformation("Intake processing cancelled.");
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Intake processing attempt {Attempt} failed for SourceId={SourceId}.", attempt, item.SourceId);
                            if (attempt >= _retryCount)
                            {
                                _logger.LogError("Intake processing: exhausted retries for SourceId={SourceId}; dropping item.", item.SourceId);
                                break;
                            }

                            var backoff = _baseBackoffMs * Math.Pow(2, attempt - 1);
                            var jitter = new Random().Next(0, (int)backoff);
                            var delayMs = (int)backoff + jitter;
                            _logger.LogInformation("Intake processing: retrying after {Delay}ms (attempt {Attempt}).", delayMs, attempt + 1);
                            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Processing queue cancelled.");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing intake queue item");
                    // continue processing subsequent items
                }
            }
        }
        
        // Bulk embed all chunks for a collection using DB paging and embedding batches.
        // This avoids many small requests when seeding; call this once after a big seed.
        public async Task BatchEmbedCollectionAsync(string collectionName, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
            {
                _logger.LogWarning("BatchEmbedCollectionAsync called with empty collectionName.");
                return;
            }

            // Page through DB to avoid loading everything into memory.
            const int dbPageSize = 1000; // how many chunk rows to read per DB page (tunable)
            var total = await _repo.CountChunksForCollectionAsync(collectionName, cancellationToken).ConfigureAwait(false);
            if (total == 0)
            {
                _logger.LogInformation("BatchEmbedCollectionAsync: no chunks found for collection {CollectionName}", collectionName);
                return;
            }

            _logger.LogInformation("BatchEmbedCollectionAsync: embedding {Total} chunks for collection {CollectionName} (dbPageSize={DbPageSize}, embedBatchSize={EmbedBatchSize})",
                total, collectionName, dbPageSize, _embeddingBatchSize);

            var page = 0;
            while (page * dbPageSize < total)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var chunkPage = await _repo.GetChunksForCollectionAsync(collectionName, page, dbPageSize, cancellationToken).ConfigureAwait(false);
                if (chunkPage == null || chunkPage.Count == 0)
                {
                    page++;
                    continue;
                }

                // Now subdivide this chunkPage into embedding batches (size _embeddingBatchSize)
                for (int i = 0; i < chunkPage.Count; i += _embeddingBatchSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var batch = chunkPage.Skip(i).Take(_embeddingBatchSize).ToList();

                    try
                    {
                        // Reuse the existing UpsertChunksToChromaAsync helper which already handles embedding and upsert.
                        await UpsertChunksToChromaAsync(batch, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "BatchEmbedCollectionAsync: embedding/upsert failed for collection {CollectionName} at dbPage {Page}, batchIndex {BatchIndex}.",
                            collectionName, page, i / _embeddingBatchSize);
                        // continue with remaining batches/pages
                    }
                }

                page++;
            }

            _logger.LogInformation("BatchEmbedCollectionAsync: completed embedding for collection {CollectionName}", collectionName);
        }
    }
}