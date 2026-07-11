using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshop.Librarian.Repositories;

namespace SovereignWorkshop.Librarian.Chroma
{
    public class ChromaVectorStore : IVectorStore
    {
        private readonly IEmbeddingProvider _embeddingProvider;
        private readonly IChromaClient _chroma;
        private readonly LibrarianRepository _repo;
        private readonly ILogger<ChromaVectorStore> _logger;

        public ChromaVectorStore(IEmbeddingProvider embeddingProvider, IChromaClient chroma, LibrarianRepository repo, ILogger<ChromaVectorStore> logger)
        {
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _repo = repo ?? throw new ArgumentNullException(nameof(repo));
            _logger = logger;
        }

        public async Task UpsertEmbeddingsForRevelationAsync(Guid revelationItemId, string collectionName, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
            {
                _logger?.LogWarning("ChromaVectorStore: empty collectionName, aborting upsert for RevelationItem {Id}", revelationItemId);
                return;
            }

            var chunks = await _repo.GetChunksForRevelationAsync(revelationItemId, ct).ConfigureAwait(false);
            if (chunks == null || chunks.Count == 0)
            {
                _logger?.LogDebug("ChromaVectorStore: no chunks found for RevelationItem {Id}", revelationItemId);
                return;
            }

            var texts = chunks.Select(c => c.Text ?? string.Empty).ToArray();

            IReadOnlyList<ReadOnlyMemory<float>> embeddings;
            try
            {
                embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(texts, EmbeddingType.Document, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "ChromaVectorStore: embedding generation failed for RevelationItem {Id}", revelationItemId);
                return;
            }

            var embeddingArrays = embeddings.Select(e => e.ToArray()).ToList();
            var ids = chunks.Select(c => c.Id.ToString()).ToArray();
            var metadatas = chunks.Select(c => new Dictionary<string, object>
            {
                { "text", c.Text ?? string.Empty },
                { "title", c.Title ?? string.Empty },
                { "sourceHash", c.SourceHash ?? string.Empty },
                { "revelationId", revelationItemId.ToString() }
            } as Dictionary<string, object>).ToList();

            try
            {
                var chromaColl = await _chroma.GetOrCreateCollectionAsync(collectionName, ct).ConfigureAwait(false);
                var chromaCollectionId = chromaColl?.Id;
                if (string.IsNullOrWhiteSpace(chromaCollectionId))
                {
                    _logger?.LogWarning("ChromaVectorStore: could not resolve collection {CollectionName}", collectionName);
                    return;
                }

                await _chroma.UpsertEmbeddingsAsync(chromaCollectionId, ids, embeddingArrays, metadatas, ct).ConfigureAwait(false);
                _logger?.LogInformation("ChromaVectorStore: upserted {Count} embeddings to collection {Collection} for RevelationItem {Id}", chunks.Count, collectionName, revelationItemId);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "ChromaVectorStore: Chroma upsert failed for RevelationItem {Id} collection {Collection}", revelationItemId, collectionName);
            }
        }

        public async Task UpsertVectorsAsync(string collectionName, IEnumerable<VectorRecord> vectors, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
            {
                _logger?.LogWarning("ChromaVectorStore: empty collectionName, aborting upsert.");
                return;
            }

            var vectorList = vectors.ToList();
            if (!vectorList.Any())
            {
                _logger?.LogDebug("ChromaVectorStore: no vectors provided for upsert.");
                return;
            }

            try
            {
                var chromaColl = await _chroma.GetOrCreateCollectionAsync(collectionName, ct).ConfigureAwait(false);
                var chromaCollectionId = chromaColl?.Id;
                if (string.IsNullOrWhiteSpace(chromaCollectionId))
                {
                    _logger?.LogWarning("ChromaVectorStore: could not resolve collection {CollectionName}", collectionName);
                    return;
                }

                var ids = vectorList.Select(v => v.Id).ToArray();
                var embeddings = vectorList.Select(v => v.Embedding).ToList();
                var metadatas = vectorList.Select(v => v.Metadata).ToList();

                await _chroma.UpsertEmbeddingsAsync(chromaCollectionId, ids, embeddings, metadatas.Cast<Dictionary<string, object>>().ToList(), ct).ConfigureAwait(false);
                _logger?.LogInformation("ChromaVectorStore: upserted {Count} vectors to collection {CollectionName}", vectorList.Count, collectionName);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "ChromaVectorStore: Chroma upsert failed for collection {CollectionName}", collectionName);
            }
        }
    }
}