using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Utils;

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
        private readonly IRerankerService _rerankerService;
        private readonly ILibrarianContextSynthesizer _contextSynthesizer;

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
            LibrarianRepository repo, IIntakeQueue intakeQueue, IChunker chunker, IDecisionQueue decisionQueue,
            IRerankerService rerankerService, ILibrarianContextSynthesizer contextSynthesizer)
        {
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _repo = repo ?? throw new ArgumentNullException(nameof(repo));
            _intakeQueue = intakeQueue ?? throw new ArgumentNullException(nameof(intakeQueue));
            _chunker = chunker ?? throw new ArgumentNullException(nameof(chunker));
            _decisionQueue = decisionQueue ?? throw new ArgumentNullException(nameof(decisionQueue));
            _rerankerService = rerankerService ?? throw new ArgumentNullException(nameof(rerankerService));
            _contextSynthesizer = contextSynthesizer ?? throw new ArgumentNullException(nameof(contextSynthesizer));

            // Read tuning values from configuration with sensible fallbacks
            _queryTopK = _configuration.GetValue<int?>("Librarian:IntakeTopK") ?? 3;
            _minRelevance = _configuration.GetValue<double?>("Codex:MinRelevanceScore") ?? 0.75;
            // Auto-accept threshold: if Layer1 sees a candidate extremely dissimilar (<= this),
            // accept/upsert automatically and DO NOT invoke Layer2 LLM reasoning.
            _autoAcceptThreshold = _configuration.GetValue<double?>("Codex:AutoAcceptThreshold") ?? 0.3;
            _retryCount = _configuration.GetValue<int?>("Librarian:RetryCount") ?? 3;
            _baseBackoffMs = _configuration.GetValue<int?>("Librarian:BaseBackoffMs") ?? 200;
            _embeddingBatchSize = _configuration.GetValue<int?>("Librarian:EmbeddingBatchSize") ?? 32;
            _layer1ChunkCheckLimit = _configuration.GetValue<int?>("Librarian:Layer1ChunkCheckLimit") ?? 10;
            _defaultCollectionName = _configuration.GetValue<string?>("Librarian:DefaultCollectionName") ??
                                     "DefaultCollection";
        }
        
        // TODO: MinRelevanceScore is used in several places. Clarify the usage/flow and possibly separate into multiple variables with clear naming conventions.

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
            var chunks = candidates.Select(c => new Chunk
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
        private async Task<List<float[]>> UpsertChunksToChromaAsync(IEnumerable<Chunk> chunks,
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
                var collectionNames = new List<string>();
                if (request.CollectionNames != null && request.CollectionNames.Any())
                {
                    collectionNames.AddRange(request.CollectionNames);
                }
#pragma warning disable CS0618 // Type or member is obsolete
                else if (!string.IsNullOrWhiteSpace(request.CollectionName))
                {
                    collectionNames.Add(request.CollectionName);
#pragma warning restore CS0618 // Type or member is obsolete
                }

                if (!collectionNames.Any())
                {
                    _logger.LogDebug("Retrieve called without any collection names; returning empty response.");
                    return response;
                }
            
                response.CollectionName = string.Join(", ", collectionNames);

                _logger.LogDebug("Retrieve: initiating concurrent query synthesis and raw document retrieval. Query length={Len}",
                    request.Query?.Length ?? 0);

                // Step 1: Concurrently generate query embedding / retrieve raw chunks from ChromaDB AND synthesize raw query using Librarian 4B model
                var retrieveTask = Task.Run(async () =>
                {
                    var rawQueryText = request.Query ?? string.Empty;
                    var localContexts = new List<string>();

                    var generated = await _embeddingProvider
                        .GenerateEmbeddingsAsync(new[] { rawQueryText }, EmbeddingType.Query,
                            cancellationToken).ConfigureAwait(false);

                    var queryVec = generated?.FirstOrDefault().ToArray() ?? Array.Empty<float>();
                    if (queryVec.Length == 0)
                    {
                        _logger.LogWarning("Retrieve task: embedding provider returned empty embedding.");
                        return localContexts;
                    }

                    foreach (var collectionName in collectionNames)
                    {
                        if (string.IsNullOrWhiteSpace(collectionName)) continue;

                        var collection = await _chroma.GetOrCreateCollectionAsync(collectionName, cancellationToken)
                            .ConfigureAwait(false);
                        if (collection == null || string.IsNullOrWhiteSpace(collection.Id))
                        {
                            _logger.LogWarning("Retrieve task: could not resolve Chroma collection for '{CollectionName}'",
                                collectionName);
                            continue;
                        }

                        // Retrieve TopK chunks (default 10) for reranking
                        var queryResult = await _chroma.QueryEmbeddingsAsync(collection.Id, queryVec, request.TopK, null, cancellationToken)
                            .ConfigureAwait(false);

                        if (queryResult != null)
                        {
                            var docs = queryResult.Documents != null && queryResult.Documents.Count > 0
                                ? queryResult.Documents[0]
                                : null;
                            var metas = queryResult.Metadatas != null && queryResult.Metadatas.Count > 0
                                ? queryResult.Metadatas[0]
                                : null;

                            var count = docs?.Count ?? metas?.Count ?? 0;
                            for (int i = 0; i < count; i++)
                            {
                                string outText;
                                if (docs != null && i < docs.Count && !string.IsNullOrWhiteSpace(docs[i]))
                                {
                                    outText = docs[i] ?? string.Empty;
                                }
                                else if (metas != null && i < metas.Count &&
                                         metas[i] is IDictionary<string, object> metaDict)
                                {
                                    if (metaDict.TryGetValue("text", out var txtObj))
                                    {
                                        outText = txtObj.ToString() ?? string.Empty;
                                    }
                                    else
                                    {
                                        outText = JsonSerializer.Serialize(metaDict);
                                    }
                                }
                                else
                                {
                                    outText = (docs != null && i < docs.Count) ? (docs[i] ?? string.Empty) : string.Empty;
                                }
                                localContexts.Add(outText);
                            }
                        }
                    }

                    return localContexts;
                }, cancellationToken);

                var synthesizeQueryTask = _contextSynthesizer.SynthesizeQueryAsync(request.Query ?? string.Empty, cancellationToken);

                // Await both tasks concurrently
                await Task.WhenAll(retrieveTask, synthesizeQueryTask).ConfigureAwait(false);

                var allContexts = await retrieveTask.ConfigureAwait(false);
                var synthesizedQuery = await synthesizeQueryTask.ConfigureAwait(false);

                var dedupedContexts = allContexts
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Select(c => c.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                _logger.LogInformation(
                    "Retrieve: retrieved {Count} raw chunks from ChromaDB. Synthesized Query: '{SynthesizedQuery}'",
                    dedupedContexts.Count,
                    synthesizedQuery);

                // Step 2: Rerank chunks using the synthesized query with the reranker model
                var rerankedChunks = new List<string>();
                if (dedupedContexts.Count > 0)
                {
                    try
                    {
                        var rerankQuery = !string.IsNullOrWhiteSpace(synthesizedQuery) ? synthesizedQuery : request.Query;

                        // 1. Pass 'null' for topK so we receive scores for all candidates
                        var rerankResults = await _rerankerService.RerankAsync(
                            rerankQuery!,
                            dedupedContexts,
                            null, 
                            cancellationToken).ConfigureAwait(false);

                        // 2. Read the minimum relevance score, falling back to a default (like 0.45)
                        double minScore = request.MinRelevanceScore ?? 0.5;

                        // 3. Filter candidates below the threshold
                        var qualifiedResults = rerankResults
                            .Where(r => r.Score >= minScore)
                            .ToList();

                        // 4. Take the top requested chunks from the qualified pool
                        rerankedChunks = qualifiedResults
                            .Take(request.TopKReranked)
                            .Select(r => r.Text)
                            .ToList();

                        _logger.LogInformation(
                            "Retrieve: reranked {RawCount} chunks using query intent. Qualified {QualifiedCount} chunks >= threshold {Threshold}. Kept top {RerankedCount} (TopKReranked={TopKReranked})",
                            dedupedContexts.Count, qualifiedResults.Count, minScore, rerankedChunks.Count, request.TopKReranked);
                    }
                    catch (Exception exRerank)
                    {
                        _logger.LogWarning(exRerank,
                            "Retrieve: reranking failed; falling back to raw deduplicated chunks (taking first {TopKReranked})",
                            request.TopKReranked);
                        rerankedChunks = dedupedContexts.Take(request.TopKReranked).ToList();
                    }
                }

                // Step 3: Synthesize chunks using Librarian 4B model if requested (rerankedChunks passed to context synthesizer)
                if (request.Synthesize && rerankedChunks.Count > 0)
                {
                    try
                    {
                        var synthesisResult = await _contextSynthesizer.SynthesizeAsync(
                            rerankedChunks,
                            cancellationToken).ConfigureAwait(false);

                        response.SynthesizedContext = synthesisResult.SynthesizedContext;
                    
                        _logger.LogInformation(
                            "Retrieve: synthesis complete ({Chunks} chunks -> ~{Tokens} tokens in {Ms}ms)",
                            synthesisResult.ChunksProcessed,
                            synthesisResult.EstimatedTokens,
                            synthesisResult.LatencyMs);
                    }
                    catch (Exception exSynth)
                    {
                        _logger.LogWarning(exSynth,
                            "Retrieve: synthesis failed; falling back to raw chunks joined as context.");
                        response.SynthesizedContext = string.Join("\n\n---\n\n", rerankedChunks);
                    }
                }

                // Always populate raw Contexts list with reranked chunks for backwards compatibility
                response.Contexts = rerankedChunks;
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

                                // Even if chunks exist, still run Layer1 relevance check and enqueue Layer2 decision when appropriate.
                                try
                                {
                                    // Compute the embed input and collection name for Layer1 when chunks already exist.
                                    var targetCollectionName = item.CollectionName ??
                                                               existingChunksForRev.FirstOrDefault()?.CollectionName ??
                                                               _defaultCollectionName;
                                    var embedInput = rev.CanonicalText ??
                                                     existingChunksForRev.FirstOrDefault()?.Text ?? string.Empty;
                                    // Delegate Layer1 decision logic to helper to avoid duplication.
                                    await PerformLayer1DecisionAsync(rev.Id, embedInput, targetCollectionName,
                                        existingChunksForRev, cancellationToken).ConfigureAwait(false);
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
                                    var chunks = candidates.Select(c => new Chunk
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
                                        // Delegate Layer1 decision logic to shared helper
                                        if (persisted != null)
                                        {
                                            var targetCollectionName = persisted.FirstOrDefault()?.CollectionName ??
                                                                       _defaultCollectionName;
                                            var embedInput = (rev.CanonicalText ?? persisted.FirstOrDefault()?.Text) ??
                                                             string.Empty;
                                            await PerformLayer1DecisionAsync(rev.Id, embedInput, targetCollectionName,
                                                persisted, cancellationToken).ConfigureAwait(false);
                                        }
                                    }
                                    catch (Exception exLayer1)
                                    {
                                        _logger.LogError(exLayer1,
                                            "Layer1 processing failed for RevelationItem {Id}; enqueuing Layer2 as fallback",
                                            rev.Id);
                                        if (persisted != null)
                                        {
                                            var drFallback = new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty,
                                                persisted.FirstOrDefault()?.CollectionName ?? _defaultCollectionName);
                                            await _decisionQueue.Writer.WriteAsync(drFallback, cancellationToken)
                                                .ConfigureAwait(false);
                                        }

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
                        [canonicalText],
                        EmbeddingType.Document,
                        cancellationToken).ConfigureAwait(false);

                    ReadOnlyMemory<float> first = new ReadOnlyMemory<float>();
                    foreach (var embedding in embeddings)
                    {
                        first = embedding;
                        break;
                    }

                    var vec = first.ToArray();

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
                            ChromaClient.ChromaQueryResult? queryResult;
                            try
                            {
                                queryResult = await _chroma
                                    .QueryEmbeddingsAsync(collectionId, vec, _queryTopK, null, cancellationToken)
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
                            var maxRelevance = 0.0;
                            if (queryResult?.Distances is { Count: > 0 } &&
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

                            // Option A: Layer2 is triggered for any item with relevance strictly between
                            // AutoAcceptThreshold and MinRelevanceScore.
                            if (maxRelevance >= _minRelevance)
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
                            else if (maxRelevance > _autoAcceptThreshold && maxRelevance < _minRelevance)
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
                                        sId, maxRelevance, _minRelevance);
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
                                        var newChunk = new Chunk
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
                                            SourceHash = ComputeSourceHash(canonicalText ?? string.Empty),
                                            CreatedUtc = DateTime.UtcNow,
                                            UpdatedUtc = DateTime.UtcNow,
                                            Version = 1
                                        };

                                        // Use repository helper to persist idempotently
                                        var persistedList = await _repo
                                            .AddChunksAsync(new[] { newChunk }, cancellationToken)
                                            .ConfigureAwait(false);
                                        if (persistedList.Count > 0)
                                        {
                                            // Mark that a chunk row exists so later upsert logic won't create duplicates
                                            chunksUpserted = true;
                                            // make chunkDetId available to downstream archival decision creation
                                            id = chunkDetId.ToString();
                                        }
                                    }
                                    else
                                    {
                                        chunksUpserted = true;
                                        id = existingChunk.Id.ToString();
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
                                        RevelationItemId = revIdForAd,
                                        Decision = "Accept",
                                        Reason = $"Layer1 auto-accept (maxRelevance={maxRelevance:F3})",
                                        DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                                        {
                                            DecidedBy = "Layer1:Accept",
                                            MaxRelevance = Math.Round(maxRelevance, 4)
                                        }),
                                        CreatedUtc = DateTime.UtcNow,
                                        UpdatedUtc = DateTime.UtcNow,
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
                                if (item.CollectionName != null)
                                {
                                    var decisionReq2 = new DecisionRequest(newSId, canonicalText ?? string.Empty,
                                        item.CollectionName);
                                    _ = _decisionQueue.Writer.WriteAsync(decisionReq2,
                                        CancellationToken.None); // fire-and-forget enqueue (non-blocking)
                                }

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
        
        private static string ComputeSourceHash(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            var hash = System.Security.Cryptography.SHA256.HashData(bytes);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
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
                if (chunkPage.Count == 0)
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
        public async Task EvaluateLayer1ForRevelationsAsync(IEnumerable<Guid>? revelationIds, string? collectionName,
            CancellationToken cancellationToken = default)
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
                        _logger.LogDebug("EvaluateLayer1ForRevelationsAsync: RevelationItem {Id} not found; skipping.",
                            revId);
                        continue;
                    }

                    var canonicalText = rev.CanonicalText ?? string.Empty;
                    var targetCollectionName = collectionName ?? _defaultCollectionName;

                    // Reuse shared Layer1 helper (no chunk list available here; helper will fetch chunks as needed).
                    await PerformLayer1DecisionAsync(revId, canonicalText, targetCollectionName, null, cancellationToken).ConfigureAwait(false);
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
        
        // Private Method: Handles Layer1 decision logic in one place to avoid duplication.
        private async Task PerformLayer1DecisionAsync(Guid revId, string canonicalText, string collectionName,
            List<Chunk>? chunksToUpsert, CancellationToken cancellationToken)
        {
            // Normalize inputs/fallbacks
            var targetCollectionName =
                string.IsNullOrWhiteSpace(collectionName) ? _defaultCollectionName : collectionName;

            // Guard: if a final decision already exists for this RevelationItem, skip creating another.
            // This ensures we only create one ArchivalDecision per RevelationItem and later update it.
            try
            {
                var revWithDecisions =
                    await _repo.GetRevelationItemAsync(revId, cancellationToken).ConfigureAwait(false);
                var hasFinalDecision = revWithDecisions?.Decisions != null &&
                                       revWithDecisions.Decisions.Any(d =>
                                           LibrarianGeneralHelpers.IsFinalDecision(d.Decision));
                if (hasFinalDecision)
                {
                    _logger.LogInformation(
                        "PerformLayer1DecisionAsync: RevelationItem {Id} already has a final decision; skipping Layer1 decision creation.",
                        revId);
                    return;
                }
            }
            catch (Exception exLoadDec)
            {
                // Non-fatal: if we can't load decisions for some reason, proceed with the logic (we'll attempt to persist).
                _logger.LogDebug(exLoadDec,
                    "PerformLayer1DecisionAsync: failed to load RevelationItem {Id} for decision-check; proceeding.",
                    revId);
            }

            // Generate query embedding
            var maxRel = 0.0;
            try
            {
                var emb = await _embeddingProvider
                    .GenerateEmbeddingsAsync([canonicalText], EmbeddingType.Query, cancellationToken)
                    .ConfigureAwait(false);
                var first = new ReadOnlyMemory<float>();
                foreach (var memory in emb)
                {
                    first = memory;
                    break;
                }

                var qvec = first.ToArray() ?? [];
                if (qvec.Length > 0)
                {
                    try
                    {
                        var chromaColl = await _chroma.GetOrCreateCollectionAsync(targetCollectionName, cancellationToken).ConfigureAwait(false);
                        var collectionId = chromaColl?.Id;
                        if (!string.IsNullOrWhiteSpace(collectionId))
                        {
                            var qres = await _chroma.QueryEmbeddingsAsync(collectionId, qvec, _queryTopK, null, cancellationToken).ConfigureAwait(false);
                            if (qres?.Distances is { Count: > 0 } && qres.Distances[0].Count > 0)
                            {
                                var dists = qres.Distances[0].ToArray();
                                var maxDist = dists.Max();
                                double[] relevances;
                                relevances = maxDist > 0.5 ? dists.Select(d => d).ToArray() : dists.Select(d => 1.0 - d).ToArray();

                                maxRel = relevances.Length > 0 ? relevances.Max() : 0.0;
                            }
                        }
                    }
                    catch (Exception qex)
                    {
                        _logger.LogDebug(qex, "PerformLayer1DecisionAsync: Chroma query failed for RevelationItem {Id}", revId);
                        maxRel = -1.0;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "PerformLayer1DecisionAsync: embedding generation failed for RevelationItem {Id}", revId);
                maxRel = -1.0;
            }

            if (maxRel >= _minRelevance)
            {
                var skipMsg = $"Layer1 skip: RevelationItem {revId} appears duplicate in collection {targetCollectionName} (maxRel={maxRel:F3})";
                _logger.LogInformation(skipMsg);
                RecordIntakeDecision(skipMsg);

                try
                {
                    var ad = new ArchivalDecision
                    {
                        Id = Guid.NewGuid(),
                        RevelationItemId = revId,
                        Decision = "Reject",
                        Reason = $"Layer1 duplicate (maxRelevance={maxRel:F3})",
                        DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                        {
                            DecidedBy = "Layer1:Reject",
                            MaxRelevance = Math.Round(maxRel, 4)
                        }),
                        Layer1MaxRelevance = Math.Round(maxRel, 4),
                        CreatedUtc = DateTime.UtcNow,
                        UpdatedUtc = DateTime.UtcNow,
                        ReviewedBy = "Layer1"
                    };
                    await _repo.AddArchivalDecisionAsync(ad, cancellationToken).ConfigureAwait(false);

                    // Link decision to all chunks for this revelation
                    try
                    {
                        await _repo.UpdateChunksArchivalDecisionIdAsync(revId, ad.Id, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exUpdate)
                    {
                        _logger.LogError(exUpdate, "PerformLayer1DecisionAsync: failed to update Chunk.ArchivalDecisionId for Revelation {RevId}", revId);
                    }
                }
                catch (Exception exAd)
                {
                    _logger.LogDebug(exAd, "PerformLayer1DecisionAsync: failed to persist Layer1 reject for {Id}", revId);
                }
            }
            else if (maxRel <= _autoAcceptThreshold)
            {
                var autoMsg = $"Layer1 auto-accept: RevelationItem {revId} novel (maxRel={maxRel:F3}) => upsert.";
                _logger.LogInformation(autoMsg);
                RecordIntakeDecision(autoMsg);

                try
                {
                    var ad = new ArchivalDecision
                    {
                        Id = Guid.NewGuid(),
                        RevelationItemId = revId,
                        Decision = "Accept",
                        Reason = $"Layer1 auto-accept (maxRelevance={maxRel:F3})",
                        DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                        {
                            DecidedBy = "Layer1:Accept",
                            MaxRelevance = Math.Round(maxRel, 4)
                        }),
                        Layer1MaxRelevance = Math.Round(maxRel, 4),
                        CreatedUtc = DateTime.UtcNow,
                        UpdatedUtc = DateTime.UtcNow,
                        ReviewedBy = "Layer1"
                    };
                    await _repo.AddArchivalDecisionAsync(ad, cancellationToken).ConfigureAwait(false);

                    // Link decision to all chunks for this revelation
                    try
                    {
                        await _repo.UpdateChunksArchivalDecisionIdAsync(revId, ad.Id, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exUpdate)
                    {
                        _logger.LogError(exUpdate, "PerformLayer1DecisionAsync: failed to update Chunk.ArchivalDecisionId for Revelation {RevId}", revId);
                    }
                }
                catch (Exception exAd)
                {
                    _logger.LogDebug(exAd, "PerformLayer1DecisionAsync: failed to persist Layer1 accept for {Id}", revId);
                }

                // Upsert chunks (use provided list if available, otherwise fetch)
                try
                {
                    List<Chunk> chunks;
                    if (chunksToUpsert != null && chunksToUpsert.Count > 0)
                        chunks = chunksToUpsert;
                    else
                        chunks = await _repo.GetChunksForRevelationAsync(revId, cancellationToken).ConfigureAwait(false);

                    if (chunks != null && chunks.Count > 0)
                    {
                        await UpsertChunksToChromaAsync(chunks, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception upEx)
                {
                    _logger.LogError(upEx, "PerformLayer1DecisionAsync: failed to upsert chunks for {Id}", revId);
                }
            }
            else
            {
                // middle band => enqueue Layer2 decision if none exists
                try
                {
                    var revWithDecisions = await _repo.GetRevelationItemAsync(revId, cancellationToken).ConfigureAwait(false);
                    // Only treat a decision as blocking if it is a FINAL decision (Accept/Reject/Merge etc).
                    var hasFinalDecision = revWithDecisions?.Decisions != null &&
                                           revWithDecisions.Decisions.Any(d => LibrarianGeneralHelpers.IsFinalDecision(d.Decision));
                    if (!hasFinalDecision)
                    {
                        // Persist a pending/escalation decision so we record the Layer1 maxRelevance that triggered escalation.
                        try
                        {
                            var template = new ArchivalDecision
                            {
                                Id = Guid.NewGuid(),
                                Decision = "Pending",
                                Reason = $"Layer1 escalation (maxRelevance={maxRel:F3})",
                                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails
                                {
                                    DecidedBy = "Layer1:Escalate",
                                    MaxRelevance = Math.Round(maxRel, 4)
                                }),
                                Layer1MaxRelevance = Math.Round(maxRel, 4),
                                CreatedUtc = DateTime.UtcNow,
                                UpdatedUtc = DateTime.UtcNow,
                                ReviewedBy = "Layer1"
                            };
                            
                            // Get-or-create pending decision (returns persisted entity including Id)
                            var persisted = await _repo.GetOrCreatePendingDecisionAsync(revId, template, cancellationToken).ConfigureAwait(false);
                            
                            // Link decision to all chunks for this revelation (if chunk rows exist)
                            try
                            {
                                await _repo.UpdateChunksArchivalDecisionIdAsync(revId, persisted.Id, cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception exUpdate)
                            {
                                _logger.LogDebug(exUpdate, "PerformLayer1DecisionAsync: failed to update Chunk.ArchivalDecisionId for Revelation {RevId}", revId);
                            }
                            
                            // Enqueue the Layer2 DecisionRequest and include the persisted ArchivalDecision.Id
                            var dr = new DecisionRequest(revId, canonicalText ?? string.Empty, targetCollectionName, null, persisted.Id);
                            await _decisionQueue.Writer.WriteAsync(dr, cancellationToken).ConfigureAwait(false);
                            RecordIntakeDecision($"Layer1 enqueued Layer2 decision for RevelationItem {revId} (maxRel={maxRel:F3}) -> ArchivalDecisionId={persisted.Id}");
                            // skip additional processing in this helper since we already persisted and enqueued
                        }
                        catch (Exception exAd)
                        {
                            _logger.LogDebug(exAd, "PerformLayer1DecisionAsync: failed to persist Layer1 escalation ArchivalDecision for {Id}", revId);
                        }
                    }
                    else
                    {
                        _logger.LogInformation("PerformLayer1DecisionAsync: skipping enqueue for {Id} because a final decision already exists", revId);
                    }
                }
                catch (Exception exEnq)
                {
                    _logger.LogError(exEnq, "PerformLayer1DecisionAsync: failed to enqueue Layer2 for {Id}", revId);
                }
            }
        }
    }
}