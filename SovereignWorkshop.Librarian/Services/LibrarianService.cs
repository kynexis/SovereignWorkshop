using System.Threading.Channels;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Interfaces;
using SovereignWorkshop.Librarian.Models;

namespace SovereignWorkshop.Librarian.Services
{
    public class LibrarianService : ILibrarianService
    {
        private readonly ChromaClient _chroma;
        private readonly ILogger<LibrarianService> _logger;
        private readonly Channel<IntakeRequest> _channel;
        private readonly IEmbeddingProvider _embeddingProvider;

        public LibrarianService(ChromaClient chroma, IEmbeddingProvider embeddingProvider, ILogger<LibrarianService> logger)
        {
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _logger = logger;
            _channel = Channel.CreateUnbounded<IntakeRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
            _ = Task.Run(() => ProcessQueueAsync(CancellationToken.None));
        }

        public async Task<RetrieveResponse> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default)
        {
            var response = new RetrieveResponse();
            try
            {
                if (string.IsNullOrWhiteSpace(request.CollectionName))
                {
                    _logger.LogDebug("Retrieve called without collection name; returning empty response for now.");
                    return response;
                }

                // Use embedding provider to create query embedding
                var generated = await _embeddingProvider.GenerateEmbeddingsAsync(new[] { request.Query ?? string.Empty }, EmbeddingType.Query, cancellationToken).ConfigureAwait(false);
                var queryVec = generated?.FirstOrDefault().ToArray() ?? Array.Empty<float>();

                if (queryVec.Length == 0)
                {
                    _logger.LogWarning("Retrieve: embedding provider returned empty embedding; returning empty response.");
                    return response;
                }

                var queryResult = await _chroma.QueryEmbeddingsAsync(request.CollectionName, queryVec, request.TopK, null, cancellationToken);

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
            if (request == null) throw new ArgumentNullException(nameof(request));
            try
            {
                await _channel.Writer.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("EnqueueIntakeAsync cancelled while writing to channel.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enqueue intake request.");
                throw;
            }
        }

        private async Task ProcessQueueAsync(CancellationToken cancellationToken)
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    _logger.LogInformation("Processing intake item for collection {Collection}", item.CollectionName);

                    // Generate document embedding for the summary candidate
                    var embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(new[] { item.SummaryCandidate ?? string.Empty }, EmbeddingType.Document, cancellationToken).ConfigureAwait(false);
                    var vec = embeddings?.FirstOrDefault().ToArray() ?? Array.Empty<float>();

                    if (vec.Length > 0 && !string.IsNullOrWhiteSpace(item.CollectionName))
                    {
                        // upsert to chroma with deterministic id (e.g., sourceId or new guid)
                        var id = !string.IsNullOrWhiteSpace(item.SourceId) ? item.SourceId : Guid.NewGuid().ToString();
                        var metadatas = new[] { new Dictionary<string, object> { { "text", item.SummaryCandidate }, { "sourceId", item.SourceId ?? string.Empty } } };
                        await _chroma.UpsertEmbeddingsAsync(await _chroma.GetOrCreateCollectionAsync(item.CollectionName, cancellationToken).ConfigureAwait(false) is ChromaClient.ChromaCollection col ? col.Id : throw new InvalidOperationException("collection missing"), new[] { id }, new[] { vec }, metadatas, cancellationToken);
                    }
                    else
                    {
                        _logger.LogWarning("Intake processing: no embedding generated or no collection specified - skipping upsert.");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing intake queue item");
                }
            }
        }
    }
}