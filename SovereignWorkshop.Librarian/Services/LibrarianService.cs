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
        private readonly IChromaClient _chroma;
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
        private readonly double _autoAcceptThreshold;
        private readonly int _retryCount;
        private readonly int _baseBackoffMs;
        private readonly int _embeddingBatchSize;
        private readonly string _defaultCollectionName;
        private readonly IDecisionQueue _decisionQueue;

        public LibrarianService(IChromaClient chroma, IEmbeddingProvider embeddingProvider,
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
            // Auto-accept threshold: if Layer1 sees a candidate extremely dissimilar (<= this),
            // accept/upsert automatically and DO NOT invoke Layer2 LLM reasoning.
            _autoAcceptThreshold = _configuration.GetValue<double?>("Codex:AutoAcceptThreshold") ?? 0.3;
            _retryCount = _configuration.GetValue<int?>("Librarian:RetryCount") ?? 3;
            _baseBackoffMs = _configuration.GetValue<int?>("Librarian:BaseBackoffMs") ?? 200;
            _embeddingBatchSize = _configuration.GetValue<int?>("Librarian:EmbeddingBatchSize") ?? 100;
            _layer1ChunkCheckLimit = _configuration.GetValue<int?>("Librarian:Layer1ChunkCheckLimit") ?? 10;
            _defaultCollectionName = _configuration.GetValue<string?>("Librarian:DefaultCollectionName") ??
                                     "DefaultCollection";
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

                _logger.LogInformation("Warmed Chroma collection cache with {Count} entries.",
                    _collectionIdCache.Count);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to warm Chroma collection cache at startup; continuing without pre-warmed cache.");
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
            var candidates = _chunker
                .Chunk(rev.CanonicalText ?? string.Empty, collectionName, rev.Part?.Book?.Id, rev.PartId).ToList();
            if (!candidates.Any())
            {
                _logger.LogInformation("RechunkRevelationAsync: no chunks produced for RevelationItem {Id}.",
                    revelationItemId);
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
                        // Persist mapping to relational DB so Collections table is populated for admin/UI uses.
                        try
                        {
                            await _repo.GetOrCreateCollectionRowAsync(collectionName, collectionId, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (Exception colEx)
                        {
                            _logger.LogDebug(colEx,
                                "Failed to persist collection row for {CollectionName} (CollectionId={CollectionId})",
                                collectionName, collectionId);
                        }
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

                    _logger.LogDebug(
                        "ProcessQueueAsync: dequeued item. CollectionName='{CollectionName}', SourceId='{SourceId}', SummaryCandidateLength={SumLen}",
                        item.CollectionName ?? "<null>",
                        item.SourceId ?? "<null>",
                        item.SummaryCandidate?.Length ?? 0);

                    _logger.LogInformation("Processing intake item for collection {Collection}", item.CollectionName);

                    // Detect if the producer set a metadata flag telling us to skip Layer2 (admin/seed path).
                    // Default: false (do not skip).
                    var skipLayer2 = false;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(item.MetadataJson))
                        {
                            using var mdDoc = JsonDocument.Parse(item.MetadataJson);
                            if (mdDoc.RootElement.ValueKind == JsonValueKind.Object &&
                                mdDoc.RootElement.TryGetProperty("skipLayer2", out var skipElem) &&
                                skipElem.ValueKind == JsonValueKind.True)
                            {
                                skipLayer2 = true;
                            }
                        }
                    }
                    catch (Exception exSkipParse)
                    {
                        _logger.LogDebug(exSkipParse, "ProcessQueueAsync: failed to parse MetadataJson (ignoring).");
                    }

                    // If a SourceId is present and it looks like a GUID, prefer loading canonical text from DB.
                    string canonicalText = item.SummaryCandidate ?? string.Empty;
                    RevelationItem? rev = null;
                    if (!string.IsNullOrWhiteSpace(item.SourceId) && Guid.TryParse(item.SourceId, out var canonicalId))
                    {
                        try
                        {
                            rev = await _repo.GetRevelationItemAsync(canonicalId, cancellationToken)
                                .ConfigureAwait(false);
                            if (rev != null && !string.IsNullOrWhiteSpace(rev.CanonicalText))
                            {
                                canonicalText = rev.CanonicalText;
                                _logger.LogDebug("ProcessQueueAsync: loaded canonical text for RevelationItem {Id}",
                                    canonicalId);
                            }
                            else
                            {
                                _logger.LogWarning(
                                    "ProcessQueueAsync: RevelationItem {Id} exists but has no canonical text; falling back to SummaryCandidate.",
                                    canonicalId);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "ProcessQueueAsync: failed to load RevelationItem {Id}; falling back to SummaryCandidate.",
                                canonicalId);
                        }
                    }

                    // If we have a RevelationItem and canonical text, chunk & persist chunks before embedding/upsert
                    var chunksUpserted = false; // <-- track whether we've created/upserted chunks for this item
                    if (rev != null && !string.IsNullOrWhiteSpace(canonicalText))
                    {
                        try
                        {
                            // If the RevelationItem already has chunks persisted (e.g. migration/structured intake),
                            // skip re-chunking here to avoid creating duplicate chunk rows with different ids.
                            var existingChunksForRev = await _repo.GetChunksForRevelationAsync(rev.Id, cancellationToken).ConfigureAwait(false);
                            if (existingChunksForRev != null && existingChunksForRev.Count > 0)
                            {
                                _logger.LogDebug(
                                    "ProcessQueueAsync: RevelationItem {Id} already has {Count} chunk(s) persisted; skipping re-chunk to avoid duplicates.",
                                    rev.Id, existingChunksForRev.Count);

                                // Mark that chunks are present so later single-document upsert is skipped.
                                chunksUpserted = true;
                                
                                // Prefer the first persisted chunk id for decision association.
                                // Make sure preferredChunkId is defined for the subsequent Layer1 branches (Accept/Reject).
                                Guid? preferredChunkId = existingChunksForRev.FirstOrDefault()?.Id;

                                // Even if chunks exist, still run Layer1 relevance check and enqueue Layer2 decision when appropriate.
                                try
                                {
                                    var targetCollectionName = item.CollectionName ?? existingChunksForRev.FirstOrDefault()?.CollectionName ?? _defaultCollectionName;
                                    var embedInput = rev.CanonicalText ?? existingChunksForRev.FirstOrDefault()?.Text ?? string.Empty;
                                    var emb = await _embeddingProvider
                                        .GenerateEmbeddingsAsync(new[] { embedInput }, EmbeddingType.Query, cancellationToken)
                                        .ConfigureAwait(false);
                                    var qvec = emb?.FirstOrDefault().ToArray() ?? Array.Empty<float>();
                                    double maxRel = 0.0;

                                    if (qvec.Length > 0)
                                    {
                                        try
                                        {
                                            var chromaColl = await _chroma.GetOrCreateCollectionAsync(targetCollectionName, cancellationToken).ConfigureAwait(false);
                                            var collectionId = chromaColl?.Id;
                                            if (!string.IsNullOrWhiteSpace(collectionId))
                                            {
                                                var qres = await _chroma.QueryEmbeddingsAsync(collectionId, qvec, _queryTopK, null, cancellationToken).ConfigureAwait(false);
                                                if (qres?.Distances != null && qres.Distances.Count > 0 && qres.Distances[0].Count > 0)
                                                {
                                                    var dists = qres.Distances[0].ToArray();
                                                    var maxDist = dists.Max();
                                                    double[] relevances;
                                                    if (maxDist > 0.5)
                                                    {
                                                        relevances = dists.Select(d => (double)d).ToArray();
                                                    }
                                                    else
                                                    {
                                                        relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                                    }
                                                    maxRel = relevances.Length > 0 ? relevances.Max() : 0.0;
                                                }
                                            }
                                        }
                                        catch (Exception qex)
                                        {
                                            _logger.LogDebug(qex,
                                                "Layer1 (existing chunks): Chroma query failed for RevelationItem {Id}",
                                                rev.Id);
                                            maxRel = -1.0;
                                        }
                                    }

                                    var threshold = _minRelevance;
                                    if (maxRel >= threshold)
                                    {
                                        var skipMsg =
                                            $"Layer1 skip (existing chunks): RevelationItem {rev.Id} appears duplicate in collection {targetCollectionName} (maxRel={maxRel:F3})";
                                        _logger.LogInformation(skipMsg);
                                        RecordIntakeDecision(skipMsg);

                                        // Persist a lightweight ArchivalDecision row indicating Layer1 rejected/skipped this item.
                                        try
                                        {
                                            var ad = new ArchivalDecision
                                            {
                                                Id = Guid.NewGuid(),
                                                // prefer the first existing chunk id for this revelation (may be null) preferredChunkId?
                                                ChunkId = preferredChunkId,
                                                RevelationItemId = rev.Id,
                                                Decision = "Reject",
                                                Reason = $"Layer1 duplicate (maxRelevance={maxRel:F3})",
                                                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(
                                                    new DecisionDetails
                                                    {
                                                        DecidedBy = "Layer1:Reject",
                                                        MaxRelevance = Math.Round(maxRel, 4)
                                                    }),
                                                CreatedUtc = DateTime.UtcNow,
                                                ReviewedBy = "Layer1"
                                            };
                                            await _repo.AddArchivalDecisionAsync(ad, cancellationToken)
                                                .ConfigureAwait(false);
                                        }
                                        catch (Exception exAd)
                                        {
                                            _logger.LogDebug(exAd,
                                                "Failed to persist Layer1 archival decision for RevelationItem {Id}",
                                                rev.Id);
                                        }
                                    }
                                    else if (maxRel <= _autoAcceptThreshold)
                                    {
                                        var autoMsg =
                                            $"Layer1 auto-accept (existing chunks): RevelationItem {rev.Id} appears novel (maxRel={maxRel:F3}) <= autoAcceptThreshold {_autoAcceptThreshold:F3}; will be upserted without Layer2.";
                                        _logger.LogInformation(autoMsg);
                                        RecordIntakeDecision(autoMsg);

                                        // Persist a lightweight ArchivalDecision row indicating Layer1 auto-accepted this item.
                                        try
                                        {
                                            var ad = new ArchivalDecision
                                            {
                                                Id = Guid.NewGuid(),
                                                ChunkId = preferredChunkId,
                                                RevelationItemId = rev.Id,
                                                Decision = "Accept",
                                                Reason = $"Layer1 auto-accept (maxRelevance={maxRel:F3})",
                                                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(
                                                    new DecisionDetails
                                                    {
                                                        DecidedBy = "Layer1:Accept",
                                                        MaxRelevance = Math.Round(maxRel, 4)
                                                    }),
                                                CreatedUtc = DateTime.UtcNow,
                                                ReviewedBy = "Layer1"
                                            };
                                            await _repo.AddArchivalDecisionAsync(ad, cancellationToken)
                                                .ConfigureAwait(false);
                                        }
                                        catch (Exception exAd)
                                        {
                                            _logger.LogDebug(exAd,
                                                "Failed to persist Layer1 archival decision (existing chunks) for RevelationItem {Id}",
                                                rev.Id);
                                        }

                                        // Immediately upsert existing persisted chunk(s) into Chroma so the vector DB contains the accepted item.
                                        // This mirrors the behavior performed by the DecisionBackgroundWorker for Layer2 decisions.
                                        try
                                        {
                                            if (existingChunksForRev != null && existingChunksForRev.Count > 0)
                                            {
                                                // Use the same helper to generate embeddings and upsert to Chroma (fires to embedding provider and Chroma).
                                                await UpsertChunksToChromaAsync(existingChunksForRev, cancellationToken)
                                                    .ConfigureAwait(false);
                                                _logger.LogInformation(
                                                    "Layer1: upserted {Count} existing chunk(s) for RevelationItem {Id} into Chroma after auto-accept.",
                                                    existingChunksForRev.Count, rev.Id);
                                            }
                                        }
                                        catch (Exception upEx)
                                        {
                                            _logger.LogError(upEx,
                                                "Layer1: failed to upsert existing chunks for RevelationItem {Id} after auto-accept.",
                                                rev.Id);
                                        }
                                            
                                        // Do not enqueue Layer2 — allow normal upsert flow to proceed.
                                    }
                                    else
                                    {
                                        // Before enqueuing, check whether an ArchivalDecision already exists for this revelation & chunk.
                                        // Use repository to read existing decisions (GetRevelationItemAsync includes Decisions navigation).
                                        var revWithDecisions = await _repo
                                            .GetRevelationItemAsync(rev.Id, cancellationToken).ConfigureAwait(false);
                                        
                                        var alreadyHasDecision = false;
                                        if (revWithDecisions?.Decisions != null && revWithDecisions.Decisions.Any())
                                        {
                                            // If any decision exists for the same chunk (when we have preferredChunkId) or any decision for the revelation, skip enqueue.
                                            if (preferredChunkId.HasValue &&
                                                revWithDecisions.Decisions.Any(d =>
                                                    d.ChunkId == preferredChunkId.Value))
                                            {
                                                alreadyHasDecision = true;
                                            }
                                            else if (!preferredChunkId.HasValue && revWithDecisions.Decisions.Any())
                                            {
                                                alreadyHasDecision = true;
                                            }
                                        }

                                        if (!alreadyHasDecision)
                                        {
                                            var dr = new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty,
                                                targetCollectionName, preferredChunkId);
                                            await _decisionQueue.Writer.WriteAsync(dr, cancellationToken)
                                                .ConfigureAwait(false);
                                        }

                                        RecordIntakeDecision(
                                            $"Layer1 (existing chunks) enqueued Layer2 decision for RevelationItem {rev.Id} (maxRel={maxRel:F3})");
                                    }
                                }
                                catch (Exception exExistingLayer1)
                                {
                                    _logger.LogError(exExistingLayer1,
                                        "Layer1 (existing chunks) failed for RevelationItem {Id}; enqueuing Layer2 as fallback",
                                        rev.Id);
                                    var drFallback = new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty,
                                        existingChunksForRev.FirstOrDefault()?.CollectionName ??
                                        _defaultCollectionName);
                                    await _decisionQueue.Writer.WriteAsync(drFallback, cancellationToken)
                                        .ConfigureAwait(false);
                                    RecordIntakeDecision(
                                        $"Layer1 fallback (existing chunks): enqueued Layer2 decision for RevelationItem {rev.Id}");
                                }

                                // Skip re-chunking because chunks already exist.
                            }
                            else
                            {
                                // Only perform chunking if we didn't detect existing chunk rows
                                var collectionName = item.CollectionName ?? rev.Part?.Book?.Title ?? "Imported";
                                var candidates = _chunker.Chunk(canonicalText, collectionName, rev.Part?.Book?.Id,
                                    rev.PartId).ToList();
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

                                    // Mark that we created chunk-level rows so the later single-document upsert is skipped.
                                    if (persisted != null && persisted.Count > 0)
                                    {
                                        chunksUpserted = true;
                                    }

                                    // Run Layer1 for newly created chunks (existing Layer1 logic preserved)
                                    try
                                    {
                                        var targetCollectionName = persisted.FirstOrDefault()?.CollectionName ??
                                                                   _defaultCollectionName;
                                        var embedInput = (rev.CanonicalText ?? persisted.FirstOrDefault()?.Text) ??
                                                         string.Empty;
                                        var emb = await _embeddingProvider
                                            .GenerateEmbeddingsAsync(new[] { embedInput }, EmbeddingType.Query,
                                                cancellationToken).ConfigureAwait(false);
                                        var qvec = emb?.FirstOrDefault().ToArray() ?? Array.Empty<float>();
                                        double maxRel = 0.0;

                                        if (qvec.Length > 0)
                                        {
                                            try
                                            {
                                                var chromaColl = await _chroma
                                                    .GetOrCreateCollectionAsync(targetCollectionName, cancellationToken)
                                                    .ConfigureAwait(false);
                                                var collectionId = chromaColl?.Id;
                                                if (!string.IsNullOrWhiteSpace(collectionId))
                                                {
                                                    var qres = await _chroma.QueryEmbeddingsAsync(collectionId, qvec,
                                                        _queryTopK, null, cancellationToken).ConfigureAwait(false);
                                                    if (qres?.Distances != null && qres.Distances.Count > 0 &&
                                                        qres.Distances[0].Count > 0)
                                                    {
                                                        var dists = qres.Distances[0].ToArray();
                                                        var maxDist = dists.Max();
                                                        double[] relevances;
                                                        if (maxDist > 0.5)
                                                        {
                                                            relevances = dists.Select(d => (double)d).ToArray();
                                                        }
                                                        else
                                                        {
                                                            relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                                        }

                                                        maxRel = relevances.Length > 0 ? relevances.Max() : 0.0;
                                                    }
                                                }
                                            }
                                            catch (Exception qex)
                                            {
                                                _logger.LogDebug(qex,
                                                    "Layer1: Chroma query failed for RevelationItem {Id}", rev.Id);
                                                maxRel = -1.0;
                                            }
                                        }

                                        var threshold = _minRelevance;
                                        if (maxRel >= threshold)
                                        {
                                            var skipMsg =
                                                $"Layer1 skip: RevelationItem {rev.Id} appears duplicate in collection {targetCollectionName} (maxRel={maxRel:F3})";
                                            _logger.LogInformation(skipMsg);
                                            RecordIntakeDecision(skipMsg);
                                        }
                                        else if (maxRel <= _autoAcceptThreshold)
                                        {
                                            var autoMsg =
                                                $"Layer1 auto-accept (existing chunks): RevelationItem {rev.Id} appears novel (maxRel={maxRel:F3}) <= autoAcceptThreshold {_autoAcceptThreshold:F3}; will be upserted without Layer2.";
                                            _logger.LogInformation(autoMsg);
                                            RecordIntakeDecision(autoMsg);

                                            // Persist a lightweight ArchivalDecision row indicating Layer1 auto-accepted this item.
                                            try
                                            {
                                                var preferredChunkId = existingChunksForRev.FirstOrDefault()?.Id;
                                                var ad = new ArchivalDecision
                                                {
                                                    Id = Guid.NewGuid(),
                                                    ChunkId = preferredChunkId,
                                                    RevelationItemId = rev.Id,
                                                    Decision = "Accept",
                                                    Reason = $"Layer1 auto-accept (maxRelevance={maxRel:F3})",
                                                    DetailsJson = ArchivalDecisionHelpers.SerializeDetails(
                                                        new DecisionDetails
                                                        {
                                                            DecidedBy = "Layer1:Accept",
                                                            MaxRelevance = Math.Round(maxRel, 4)
                                                        }),
                                                    CreatedUtc = DateTime.UtcNow,
                                                    ReviewedBy = "Layer1"
                                                };
                                                await _repo.AddArchivalDecisionAsync(ad, cancellationToken)
                                                    .ConfigureAwait(false);
                                            }
                                            catch (Exception exAd)
                                            {
                                                _logger.LogDebug(exAd,
                                                    "Failed to persist Layer1 archival decision (existing chunks) for RevelationItem {Id}",
                                                    rev.Id);
                                            }
                                            
                                            // Immediately upsert the newly persisted chunk rows into Chroma so the vector DB contains the accepted item.
                                            try
                                            {
                                                if (persisted != null && persisted.Count > 0)
                                                {
                                                    await UpsertChunksToChromaAsync(persisted, cancellationToken)
                                                        .ConfigureAwait(false);
                                                    _logger.LogInformation(
                                                        "Layer1: upserted {Count} newly created chunk(s) for RevelationItem {Id} into Chroma after auto-accept.",
                                                        persisted.Count, rev.Id);
                                                }
                                            }
                                            catch (Exception upEx)
                                            {
                                                _logger.LogError(upEx,
                                                    "Layer1: failed to upsert newly created chunks for RevelationItem {Id} after auto-accept.",
                                                    rev.Id);
                                            }
                                            // Do not enqueue Layer2 — allow normal upsert flow to proceed.
                                        }
                                        else
                                        {
                                            var preferredChunkId = persisted.FirstOrDefault()?.Id;
                                            // Check for existing decisions on this revelation/chunk before enqueueing
                                            var revWithDecisions = await _repo
                                                .GetRevelationItemAsync(rev.Id, cancellationToken)
                                                .ConfigureAwait(false);

                                            var alreadyHasDecision = false;
                                            if (revWithDecisions?.Decisions != null && revWithDecisions.Decisions.Any())
                                            {
                                                if (preferredChunkId.HasValue &&
                                                    revWithDecisions.Decisions.Any(d =>
                                                        d.ChunkId == preferredChunkId.Value))
                                                    alreadyHasDecision = true;
                                                else if (!preferredChunkId.HasValue && revWithDecisions.Decisions.Any())
                                                    alreadyHasDecision = true;
                                            }

                                            if (!alreadyHasDecision)
                                            {
                                                var dr = new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty,
                                                    targetCollectionName, preferredChunkId);
                                                await _decisionQueue.Writer.WriteAsync(dr, cancellationToken)
                                                    .ConfigureAwait(false);
                                            }

                                            RecordIntakeDecision(
                                                $"Layer1 enqueued Layer2 decision for RevelationItem {rev.Id} (maxRel={maxRel:F3})");
                                        }
                                    }
                                    catch (Exception exLayer1)
                                    {
                                        _logger.LogError(exLayer1,
                                            "Layer1 processing failed for RevelationItem {Id}; enqueuing Layer2 as fallback",
                                            rev.Id);
                                        var drFallback = new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty,
                                            persisted.FirstOrDefault()?.CollectionName ?? _defaultCollectionName);
                                        await _decisionQueue.Writer.WriteAsync(drFallback, cancellationToken)
                                            .ConfigureAwait(false);
                                        RecordIntakeDecision(
                                            $"Layer1 fallback: enqueued Layer2 decision for RevelationItem {rev.Id}");
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex,
                                "ProcessQueueAsync: chunking or persistence failed for RevelationItem {Id}", rev.Id);
                        }
                    }

                    // 1) Generate document embedding for the (possibly DB-sourced) canonicalText
                    // If chunks were created & upserted above, SKIP the single canonical upsert to avoid duplicate records.
                    if (chunksUpserted)
                    {
                        _logger.LogDebug(
                            "Skipping canonical single-item upsert because chunk-level upserts were performed for RevelationItem {Id}",
                            rev?.Id);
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
                        _logger.LogWarning(
                            "Intake processing: no embedding generated for item with SourceId={SourceId}; skipping.",
                            item.SourceId);
                        continue;
                    }

                    // --- DEBUG LOGGING: vector diagnostics (norm + first few values) ---
                    try
                    {
                        double norm = 0;
                        foreach (var v in vec) norm += (double)v * v;
                        norm = Math.Sqrt(norm);
                        var preview = string.Join(",", vec.Take(8).Select(f => f.ToString("F6")));
                        _logger.LogDebug(
                            "Embedding debug: SourceId={SourceId}, vecLen={Len}, norm={Norm:F6}, preview=[{Preview}]",
                            item.SourceId, vec.Length, norm, preview);
                    }
                    catch (Exception dbgEx)
                    {
                        _logger.LogDebug(dbgEx, "Embedding debug failed for SourceId={SourceId}", item.SourceId);
                    }
                    // --- END DEBUG LOGGING ---

                    if (string.IsNullOrWhiteSpace(item.CollectionName))
                    {
                        _logger.LogWarning(
                            "Intake processing: no collection name specified for SourceId={SourceId}; skipping upsert.",
                            item.SourceId);
                        continue;
                    }

                    int attempt = 0;
                    while (true)
                    {
                        attempt++;
                        try
                        {
                            // Ensure collection exists and get its id
                            var collection = await _chroma
                                .GetOrCreateCollectionAsync(item.CollectionName, cancellationToken)
                                .ConfigureAwait(false);
                            if (collection == null || string.IsNullOrWhiteSpace(collection.Id))
                            {
                                _logger.LogWarning(
                                    "Intake processing: could not get or create Chroma collection '{CollectionName}'.",
                                    item.CollectionName);
                                break;
                            }

                            var collectionId = collection.Id;

                            // Query top-K nearest neighbors (use configured TopK)
                            var usedTopK = _queryTopK;
                            ChromaClient.ChromaQueryResult? queryResult = null;
                            try
                            {
                                queryResult = await _chroma
                                    .QueryEmbeddingsAsync(collectionId, vec, usedTopK, null, cancellationToken)
                                    .ConfigureAwait(false);
                            }
                            catch (Exception qex)
                            {
                                _logger.LogWarning(qex,
                                    "Intake processing: Chroma query failed for collection {CollectionId} on attempt {Attempt}.",
                                    collectionId, attempt);
                                throw;
                            }

                            // Debug: log raw distances and top result metadata text for inspection
                            try
                            {
                                if (queryResult?.Metadatas != null && queryResult.Metadatas.Count > 0 &&
                                    queryResult.Metadatas[0].Count > 0)
                                {
                                    // Attempt to stringify metadata for the top-1 result if available
                                    var meta0 = queryResult.Metadatas[0][0];
                                    string metaText =
                                        meta0 is IDictionary<string, object> md && md.TryGetValue("text", out var t)
                                            ? (t?.ToString() ?? "")
                                            : JsonSerializer.Serialize(meta0);
                                    _logger.LogDebug(
                                        "Chroma debug: Top metadata text (idx0) for collection {Collection}: {MetaPreview}",
                                        item.CollectionName,
                                        metaText.Length > 300 ? metaText.Substring(0, 300) + "..." : metaText);
                                }
                            }
                            catch (Exception dbgEx)
                            {
                                _logger.LogDebug(dbgEx, "Chroma metadata debug failed for collection {Collection}",
                                    item.CollectionName);
                            }
                            // End debug logging

                            // Compute max relevance across returned distances (handle whether Chroma returned
                            // distances or similarities).
                            double maxRelevance = 0.0;
                            if (queryResult?.Distances != null && queryResult.Distances.Count > 0 &&
                                queryResult.Distances[0].Count > 0)
                            {
                                var dists = queryResult.Distances[0].ToArray();
                                // Log raw distances for debugging
                                _logger.LogDebug(
                                    "Chroma debug: raw distances for collection {Collection}: {DistancesRaw}",
                                    item.CollectionName, string.Join(",", dists.Select(d => d.ToString("F6"))));

                                // Heuristic: if distances look like "similarities" (values high near 1.0),
                                // use them directly as relevance. Otherwise treat as distances and compute 1 - d.
                                // Choose "similarities" when max distance value is > 0.5 (typical similarity range).
                                var maxDist = dists.Max();
                                double[] relevances;
                                if (maxDist > 0.5)
                                {
                                    // Chroma returned similarities (higher is more similar)
                                    relevances = dists.Select(d => (double)d).ToArray();
                                    _logger.LogDebug(
                                        "Chroma debug: interpreting returned numbers as similarities (max={Max})",
                                        maxDist);
                                }
                                else
                                {
                                    // Chroma returned distances (lower = more similar), convert to relevance
                                    relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                    _logger.LogDebug(
                                        "Chroma debug: interpreting returned numbers as distances (max={Max}); converting with 1.0 - distance",
                                        maxDist);
                                }

                                maxRelevance = relevances.Max();
                                _logger.LogDebug(
                                    "Chroma query distances for collection {Collection}: {Distances}. Computed relevances: {Relevances}. MaxRelevance={Max}",
                                    item.CollectionName, string.Join(",", dists.Select(d => d.ToString("F6"))),
                                    string.Join(",", relevances.Select(r => r.ToString("F6"))),
                                    maxRelevance);
                            }
                            else
                            {
                                _logger.LogDebug("Chroma query returned no distances for collection {Collection}.",
                                    item.CollectionName);
                            }

                            var threshold = _minRelevance;
                            // Option A: Layer2 is triggered for any item with relevance strictly between
                            // AutoAcceptThreshold and MinRelevanceScore.
                            if (maxRelevance >= threshold)
                            {
                                var skipMsg =
                                    $"Intake processing: candidate (SourceId={item.SourceId}) is similar (maxRelevance={maxRelevance:F3}) to existing content in collection {item.CollectionName}; skipping upsert.";
                                _logger.LogInformation(skipMsg);
                                RecordIntakeDecision(skipMsg);
                                break;
                            }
                            else if (maxRelevance <= _autoAcceptThreshold)
                            {
                                // Very dissimilar → auto-accept/upsert (no Layer2).
                                var autoMsg =
                                    $"Intake processing: candidate (SourceId={item.SourceId}) auto-accepted (maxRelevance={maxRelevance:F3}) <= autoAcceptThreshold {_autoAcceptThreshold:F3}; proceeding to upsert.";
                                _logger.LogInformation(autoMsg);
                                RecordIntakeDecision(autoMsg);
                                // Continue with upsert flow (do not enqueue Layer2)
                            }
                            else if (maxRelevance > _autoAcceptThreshold && maxRelevance < threshold)
                            {
                                // In the middle band => enqueue Layer2 for LLM reasoning.
                                if (Guid.TryParse(item.SourceId, out var sId))
                                {
                                    var decisionReq = new DecisionRequest(sId, canonicalText ?? string.Empty,
                                        item.CollectionName);
                                    await _decisionQueue.Writer.WriteAsync(decisionReq, cancellationToken)
                                        .ConfigureAwait(false);
                                    _logger.LogInformation(
                                        "Enqueued Layer2 decision for RevelationItem {Id} (maxRelevance={Max:F3}, threshold={Thresh:F3})",
                                        sId, maxRelevance, threshold);
                                    RecordIntakeDecision(
                                        $"Enqueued Layer2 decision for {sId} maxRelevance={maxRelevance:F3}");
                                }

                                // Continue to next attempt/loop (do not upsert since we're deferring to LLM)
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

                            // If we haven't created chunk rows earlier (chunksUpserted == false) create a deterministic Chunk
                            // so decisions can be associated with a concrete chunkId. Only create when we have a revelation id.
                            if (!chunksUpserted && Guid.TryParse(item.SourceId, out var revGuid))
                            {
                                try
                                {
                                    // Deterministic id derived from collectionName + canonical + revelation id ensures idempotency.
                                    var chunkDetId = CreateDeterministicGuid(
                                        (item.CollectionName ?? _defaultCollectionName) +
                                        (canonicalText ?? string.Empty) + $"|revelation:{revGuid}");
                                    var existingChunk = await _repo.GetChunkAsync(chunkDetId, cancellationToken)
                                        .ConfigureAwait(false);
                                    if (existingChunk == null)
                                    {
                                        var newChunk = new Data.Chunk
                                        {
                                            Id = chunkDetId,
                                            RevelationItemId = revGuid,
                                            PartId = rev?.PartId ?? Guid.Empty,
                                            BookId = rev?.Part?.Book?.Id,
                                            CollectionName = item.CollectionName ?? _defaultCollectionName,
                                            ChunkType = "Revelation",
                                            Text = canonicalText ?? string.Empty,
                                            Title = (rev?.Title ?? "Imported")?.Substring(0,
                                                Math.Min(120, rev?.Title?.Length ?? 0)),
                                            CreatedUtc = DateTime.UtcNow,
                                            UpdatedUtc = DateTime.UtcNow,
                                            Version = 1
                                        };

                                        // Use repository helper to persist idempotently
                                        var persistedList = await _repo
                                            .AddChunksAsync(new[] { newChunk }, cancellationToken)
                                            .ConfigureAwait(false);
                                        if (persistedList != null && persistedList.Count > 0)
                                        {
                                            // Mark that a chunk row exists so later upsert logic won't create duplicates
                                            chunksUpserted = true;
                                        }
                                    }
                                    else
                                    {
                                        chunksUpserted = true;
                                    }
                                }
                                catch (Exception exChunkCreate)
                                {
                                    _logger.LogDebug(exChunkCreate,
                                        "Failed to create deterministic chunk for RevelationItem {RevId}", revGuid);
                                }
                            }

                            await _chroma.UpsertEmbeddingsAsync(collectionId, new[] { id }, new[] { vec }, metadatas,
                                cancellationToken).ConfigureAwait(false);

                            var upsertMsg =
                                $"Intake processing: upserted embedding id={id} into collection {item.CollectionName}";
                            _logger.LogInformation(upsertMsg);
                            RecordIntakeDecision(upsertMsg);

                            // Persist a lightweight ArchivalDecision row indicating Layer1 accepted/upserted this item.
                            try
                            {
                                if (Guid.TryParse(item.SourceId, out var revIdForAd))
                                {
                                    var ad = new ArchivalDecision
                                    {
                                        Id = Guid.NewGuid(),
                                        ChunkId = null,
                                        RevelationItemId = revIdForAd,
                                        Decision = "Accept",
                                        Reason = $"Layer1 auto-accept (maxRelevance={maxRelevance:F3})",
                                        DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                                        {
                                            DecidedBy = "Layer1:Accept",
                                            MaxRelevance = Math.Round(maxRelevance, 4)
                                        }),
                                        CreatedUtc = DateTime.UtcNow,
                                        ReviewedBy = "Layer1"
                                    };
                                    await _repo.AddArchivalDecisionAsync(ad, cancellationToken).ConfigureAwait(false);
                                }
                            }
                            catch (Exception exAd2)
                            {
                                _logger.LogDebug(exAd2,
                                    "Failed to persist Layer1 archival decision after upsert for SourceId {SourceId}",
                                    item.SourceId);
                            }

                            // Only optionally enqueue Layer2 if this was NOT an auto-accept path.
                            if (maxRelevance > _autoAcceptThreshold && Guid.TryParse(item.SourceId, out var newSId))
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
                            _logger.LogError(ex, "Intake processing attempt {Attempt} failed for SourceId={SourceId}.",
                                attempt, item.SourceId);
                            if (attempt >= _retryCount)
                            {
                                _logger.LogError(
                                    "Intake processing: exhausted retries for SourceId={SourceId}; dropping item.",
                                    item.SourceId);
                                break;
                            }

                            var backoff = _baseBackoffMs * Math.Pow(2, attempt - 1);
                            var jitter = new Random().Next(0, (int)backoff);
                            var delayMs = (int)backoff + jitter;
                            _logger.LogInformation("Intake processing: retrying after {Delay}ms (attempt {Attempt}).",
                                delayMs, attempt + 1);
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
        public async Task BatchEmbedCollectionAsync(string collectionName,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
            {
                _logger.LogWarning("BatchEmbedCollectionAsync called with empty collectionName.");
                return;
            }

            // Page through DB to avoid loading everything into memory.
            const int dbPageSize = 1000; // how many chunk rows to read per DB page (tunable)
            var total = await _repo.CountChunksForCollectionAsync(collectionName, cancellationToken)
                .ConfigureAwait(false);
            if (total == 0)
            {
                _logger.LogInformation("BatchEmbedCollectionAsync: no chunks found for collection {CollectionName}",
                    collectionName);
                return;
            }

            _logger.LogInformation(
                "BatchEmbedCollectionAsync: embedding {Total} chunks for collection {CollectionName} (dbPageSize={DbPageSize}, embedBatchSize={EmbedBatchSize})",
                total, collectionName, dbPageSize, _embeddingBatchSize);

            var page = 0;
            while (page * dbPageSize < total)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var chunkPage = await _repo
                    .GetChunksForCollectionAsync(collectionName, page, dbPageSize, cancellationToken)
                    .ConfigureAwait(false);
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
                        _logger.LogError(ex,
                            "BatchEmbedCollectionAsync: embedding/upsert failed for collection {CollectionName} at dbPage {Page}, batchIndex {BatchIndex}.",
                            collectionName, page, i / _embeddingBatchSize);
                        // continue with remaining batches/pages
                    }
                }

                page++;
            }

            _logger.LogInformation("BatchEmbedCollectionAsync: completed embedding for collection {CollectionName}",
                collectionName);
        }
        
        // TODO: move to a separate helper class? Duplicated in LibrarianController.
        // Helper: create a deterministic GUID from a string input (use SHA256 and first 16 bytes).
        // This makes Chunk.Id stable for the same canonical text, improving idempotency across re-sends.
        private static Guid CreateDeterministicGuid(string input)
        {
            if (string.IsNullOrEmpty(input)) return Guid.NewGuid();
            var bytes = System.Text.Encoding.UTF8.GetBytes(input);
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(bytes);
            // take first 16 bytes of hash to construct a GUID
            var guidBytes = new byte[16];
            Array.Copy(hash, 0, guidBytes, 0, 16);
            return new Guid(guidBytes);
        }
        
        // Evaluate Layer1 logic for a list of created RevelationItem IDs after their chunks have been embedded.
        // This mirrors the Layer1 checks performed in ProcessQueueAsync so decisions remain consistent.
        public async Task EvaluateLayer1ForRevelationsAsync(IEnumerable<Guid> revelationIds, string collectionName, CancellationToken cancellationToken = default)
        {
            if (revelationIds == null) return;
            var ids = revelationIds.ToList();
            if (ids.Count == 0) return;

            foreach (var revId in ids)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var rev = await _repo.GetRevelationItemAsync(revId, cancellationToken).ConfigureAwait(false);
                    if (rev == null)
                    {
                        _logger.LogDebug("EvaluateLayer1ForRevelationsAsync: RevelationItem {Id} not found; skipping.", revId);
                        continue;
                    }

                    var canonicalText = rev.CanonicalText ?? string.Empty;
                    var targetCollectionName = collectionName ?? _defaultCollectionName;

                    // Generate a query embedding for canonical text
                    var emb = await _embeddingProvider.GenerateEmbeddingsAsync(new[] { canonicalText }, EmbeddingType.Query, cancellationToken).ConfigureAwait(false);
                    var qvec = emb?.FirstOrDefault().ToArray() ?? Array.Empty<float>();
                    double maxRel = 0.0;

                    if (qvec.Length > 0)
                    {
                        try
                        {
                            var chromaColl = await _chroma.GetOrCreateCollectionAsync(targetCollectionName, cancellationToken).ConfigureAwait(false);
                            var collectionId = chromaColl?.Id;
                            if (!string.IsNullOrWhiteSpace(collectionId))
                            {
                                var qres = await _chroma.QueryEmbeddingsAsync(collectionId, qvec, _queryTopK, null, cancellationToken).ConfigureAwait(false);
                                if (qres?.Distances != null && qres.Distances.Count > 0 && qres.Distances[0].Count > 0)
                                {
                                    var dists = qres.Distances[0].ToArray();
                                    var maxDist = dists.Max();
                                    double[] relevances;
                                    if (maxDist > 0.5)
                                    {
                                        relevances = dists.Select(d => (double)d).ToArray();
                                    }
                                    else
                                    {
                                        relevances = dists.Select(d => 1.0 - (double)d).ToArray();
                                    }
                                    maxRel = relevances.Length > 0 ? relevances.Max() : 0.0;
                                }
                            }
                        }
                        catch (Exception qex)
                        {
                            _logger.LogDebug(qex, "EvaluateLayer1ForRevelationsAsync: Chroma query failed for RevelationItem {Id}", revId);
                            maxRel = -1.0;
                        }
                    }

                    var threshold = _minRelevance;

                    if (maxRel >= threshold)
                    {
                        var skipMsg = $"Layer1 skip (post-seed): RevelationItem {revId} appears duplicate in collection {targetCollectionName} (maxRel={maxRel:F3})";
                        _logger.LogInformation(skipMsg);
                        RecordIntakeDecision(skipMsg);

                        // Persist a lightweight ArchivalDecision row indicating Layer1 rejected/skipped this item.
                        try
                        {
                            var ad = new ArchivalDecision
                            {
                                Id = Guid.NewGuid(),
                                ChunkId = null,
                                RevelationItemId = revId,
                                Decision = "Reject",
                                Reason = $"Layer1 duplicate (maxRelevance={maxRel:F3})",
                                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                                {
                                    DecidedBy = "Layer1:Reject",
                                    MaxRelevance = Math.Round(maxRel, 4)
                                }),
                                CreatedUtc = DateTime.UtcNow,
                                ReviewedBy = "Layer1"
                            };
                            await _repo.AddArchivalDecisionAsync(ad, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exAd)
                        {
                            _logger.LogDebug(exAd, "EvaluateLayer1ForRevelationsAsync: failed to persist Layer1 reject for {Id}", revId);
                        }
                    }
                    else if (maxRel <= _autoAcceptThreshold)
                    {
                        var autoMsg = $"Layer1 auto-accept (post-seed): RevelationItem {revId} novel (maxRel={maxRel:F3}) => upsert.";
                        _logger.LogInformation(autoMsg);
                        RecordIntakeDecision(autoMsg);

                        // Persist ArchivalDecision Accept and ensure chunks are upserted (call UpsertChunksToChromaAsync on existing chunks)
                        try
                        {
                            var ad = new ArchivalDecision
                            {
                                Id = Guid.NewGuid(),
                                ChunkId = null,
                                RevelationItemId = revId,
                                Decision = "Accept",
                                Reason = $"Layer1 auto-accept (maxRelevance={maxRel:F3})",
                                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                                {
                                    DecidedBy = "Layer1:Accept",
                                    MaxRelevance = Math.Round(maxRel, 4)
                                }),
                                CreatedUtc = DateTime.UtcNow,
                                ReviewedBy = "Layer1"
                            };
                            await _repo.AddArchivalDecisionAsync(ad, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exAd)
                        {
                            _logger.LogDebug(exAd, "EvaluateLayer1ForRevelationsAsync: failed to persist Layer1 accept for {Id}", revId);
                        }

                        // Upsert the persisted chunk rows for this revelation into Chroma now.
                        try
                        {
                            var chunks = await _repo.GetChunksForRevelationAsync(revId, cancellationToken).ConfigureAwait(false);
                            if (chunks != null && chunks.Count > 0)
                            {
                                await UpsertChunksToChromaAsync(chunks, cancellationToken).ConfigureAwait(false);
                            }
                        }
                        catch (Exception upEx)
                        {
                            _logger.LogError(upEx, "EvaluateLayer1ForRevelationsAsync: failed to upsert chunks for {Id}", revId);
                        }
                    }
                    else
                    {
                        // middle band => enqueue Layer2 decision (same guard for existing decisions as in ProcessQueueAsync)
                        try
                        {
                            var revWithDecisions = await _repo.GetRevelationItemAsync(revId, cancellationToken).ConfigureAwait(false);
                            var alreadyHasDecision = revWithDecisions?.Decisions != null && revWithDecisions.Decisions.Any();
                            if (!alreadyHasDecision)
                            {
                                var dr = new DecisionRequest(revId, rev.CanonicalText ?? string.Empty, targetCollectionName);
                                await _decisionQueue.Writer.WriteAsync(dr, cancellationToken).ConfigureAwait(false);
                                RecordIntakeDecision($"Layer1 (post-seed) enqueued Layer2 decision for RevelationItem {revId} (maxRel={maxRel:F3})");
                            }
                            else
                            {
                                _logger.LogInformation("EvaluateLayer1ForRevelationsAsync: skipping enqueue for {Id} because decision already exists", revId);
                            }
                        }
                        catch (Exception exEnq)
                        {
                            _logger.LogError(exEnq, "EvaluateLayer1ForRevelationsAsync: failed to enqueue Layer2 for {Id}", revId);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInformation("EvaluateLayer1ForRevelationsAsync: cancellation requested; aborting.");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "EvaluateLayer1ForRevelationsAsync: failed for RevelationItem {Id}", revId);
                    // continue to next id
                }
            }
        }
    }
}