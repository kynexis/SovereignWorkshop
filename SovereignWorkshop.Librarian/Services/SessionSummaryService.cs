using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Utils;

namespace SovereignWorkshop.Librarian.Services;

public class SessionSummaryService : ISessionSummaryService
{
    private readonly IEmbeddingProvider _embeddingProvider;
    private readonly IVectorStore _vectorStore;
    private readonly ILogger<SessionSummaryService> _logger;
    private readonly IConfiguration _configuration;

    public SessionSummaryService(IEmbeddingProvider embeddingProvider, IVectorStore vectorStore, ILogger<SessionSummaryService> logger, IConfiguration configuration)
    {
        _embeddingProvider = embeddingProvider;
        _vectorStore = vectorStore;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task ProcessSessionSummaryAsync(SessionSummary summary, CancellationToken cancellationToken)
    {
        try
        {
            var chunkSize = _configuration.GetValue<int>("Librarian:SessionSummary:ChunkSize", 1024);
            var chunkOverlap = _configuration.GetValue<int>("Librarian:SessionSummary:ChunkOverlap", 100);

            _logger.LogInformation("Processing session summary {SummaryId} for session {SessionId}.", summary.Id, summary.SessionId);

            var chunks = TextProcessingHelpers.RecursiveCharacterTextSplitter(summary.Content, chunkSize, chunkOverlap);

            if (!chunks.Any())
            {
                _logger.LogWarning("Session summary {SummaryId} resulted in no chunks.", summary.Id);
                return;
            }

            _logger.LogInformation("Generated {ChunkCount} chunks for session summary {SummaryId}.", chunks.Count, summary.Id);

            var embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(chunks, EmbeddingType.Document, cancellationToken);

            if (embeddings == null || !embeddings.Any())
            {
                _logger.LogError("Failed to generate embeddings for session summary {SummaryId}.", summary.Id);
                return;
            }

            var collectionName = $"session_{summary.SessionId}";

            var vectorRecords = new List<VectorRecord>();
            for (int i = 0; i < chunks.Count; i++)
            {
                var metadata = new Dictionary<string, object>
                {
                    { "text", chunks[i] },
                    { "summary_id", summary.Id.ToString() },
                    { "session_id", summary.SessionId },
                    { "chunk_index", i },
                    { "created_utc", DateTime.UtcNow }
                };
                
                var id = $"{summary.Id}-{i}";

                vectorRecords.Add(new VectorRecord
                {
                    Id = id,
                    Embedding = embeddings[i].ToArray(),
                    Metadata = metadata
                });
            }
            
            await _vectorStore.UpsertVectorsAsync(collectionName, vectorRecords, cancellationToken);

            _logger.LogInformation("Successfully upserted {VectorCount} vectors for session summary {SummaryId} to collection {CollectionName}.", vectorRecords.Count, summary.Id, collectionName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An error occurred while processing session summary {SummaryId}.", summary.Id);
            throw;
        }
    }
}
