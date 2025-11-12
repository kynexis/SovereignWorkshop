using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;
using SovereignWorkshop.Librarian.Models;
using SovereignWorkshop.Librarian.Chroma;

namespace SovereignWorkshop.Librarian.Services
{
    // Very small, phase-0 librarian service:
    // - RetrieveAsync: generates an embedding (stub or injected provider) and queries Chroma via a local ChromaClient (copied into this project).
    // - EnqueueIntakeAsync: enqueues intake items into an in-memory queue for background processing.
    public class LibrarianService : ILibrarianService
    {
        private readonly Chroma.ChromaClient _chroma;
        private readonly ILogger<LibrarianService> _logger;
        private readonly Channel<IntakeRequest> _channel;

        public LibrarianService(Chroma.ChromaClient chroma, ILogger<LibrarianService> logger)
        {
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _logger = logger;
            _channel = Channel.CreateUnbounded<IntakeRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
            // Start background consumer
            _ = Task.Run(() => ProcessQueueAsync(CancellationToken.None));
        }

        public async Task<RetrieveResponse> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default)
        {
            // Phase 0: For now assume an embedding provider is available - but to keep phase-0 simple,
            // we'll rely on a naive hack: query Chroma without embedding by using query text in a where clause is not supported.
            // So for now this method delegates to a (potentially) existing Chroma collection name and uses a placeholder.
            //
            // In subsequent iterations, inject a real IEmbeddingProvider here and call _chroma.QueryEmbeddingsAsync.
            var response = new RetrieveResponse();
            try
            {
                // For phase 0, attempt to use a collection name if provided, otherwise return empty.
                if (string.IsNullOrWhiteSpace(request.CollectionName))
                {
                    _logger.LogDebug("Retrieve called without collection name; returning empty response for now.");
                    return response;
                }

                // Placeholder: query using a fake embedding (zero vector) expecting Chroma will return something.
                // Replace with real embeddings in Phase 1.
                var fakeEmbedding = new float[1024];
                var queryResult = await _chroma.QueryEmbeddingsAsync(request.CollectionName, fakeEmbedding, request.TopK, null, cancellationToken);

                if (queryResult?.Documents != null && queryResult.Documents.Count > 0)
                {
                    var docs = queryResult.Documents[0];
                    foreach (var doc in docs)
                    {
                        response.Contexts.Add(doc ?? string.Empty);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during Librarian.RetrieveAsync");
            }

            return response;
        }

        public async Task EnqueueIntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default)
        {
            await _channel.Writer.WriteAsync(request, cancellationToken);
        }

        private async Task ProcessQueueAsync(CancellationToken cancellationToken)
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    _logger.LogInformation("Processing intake item for collection {Collection}", item.CollectionName);
                    // Phase 0: Minimal processing - persist to DB or call Chroma upsert in later phases.
                    // For now just log the item and continue.
                    _logger.LogDebug("Intake item: SourceId={SourceId}, SummaryCandidate={Summary}", item.SourceId, item.SummaryCandidate?.Substring(0, Math.Min(200, item.SummaryCandidate?.Length ?? 0)));
                    // TODO: later -> embed + upsert into Chroma and persist metadata to Librarian DB
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing intake queue item");
                }
            }
        }
    }
}