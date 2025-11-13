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
        private readonly IConfiguration _configuration;

        // Configurable defaults read from IConfiguration
        private readonly int _queryTopK;
        private readonly double _minRelevance;
        private readonly int _retryCount;
        private readonly int _baseBackoffMs;

        public LibrarianService(ChromaClient chroma, IEmbeddingProvider embeddingProvider, ILogger<LibrarianService> logger, IConfiguration configuration)
        {
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _embeddingProvider = embeddingProvider ?? throw new ArgumentNullException(nameof(embeddingProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

            // Read tuning values from configuration with sensible fallbacks
            _queryTopK = _configuration.GetValue<int?>("Librarian:IntakeTopK") ?? 10;
            _minRelevance = _configuration.GetValue<double?>("Codex:MinRelevanceScore") ?? 0.75;
            _retryCount = _configuration.GetValue<int?>("Librarian:RetryCount") ?? 3;
            _baseBackoffMs = _configuration.GetValue<int?>("Librarian:BaseBackoffMs") ?? 200;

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

                    // 1) Generate document embedding for the summary candidate
                    var embeddings = await _embeddingProvider.GenerateEmbeddingsAsync(
                        new[] { item.SummaryCandidate ?? string.Empty },
                        EmbeddingType.Document,
                        cancellationToken).ConfigureAwait(false);

                    var vec = embeddings?.FirstOrDefault().ToArray() ?? Array.Empty<float>();

                    if (vec.Length == 0)
                    {
                        _logger.LogWarning("Intake processing: no embedding generated for item with SourceId={SourceId}; skipping.", item.SourceId);
                        continue;
                    }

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

                            // Compute max relevance across returned distances
                            double maxRelevance = 0.0;
                            if (queryResult?.Distances != null && queryResult.Distances.Count > 0 && queryResult.Distances[0].Count > 0)
                            {
                                var dists = queryResult.Distances[0];
                                var relevances = dists.Select(d => 1.0 - d).ToArray();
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
                            if (maxRelevance >= threshold)
                            {
                                _logger.LogInformation("Intake processing: candidate (SourceId={SourceId}) is similar (maxRelevance={Relevance:F3}) to existing content in collection {CollectionName}; skipping upsert.",
                                    item.SourceId, maxRelevance, item.CollectionName);
                                break;
                            }

                            // Upsert embedding
                            var id = !string.IsNullOrWhiteSpace(item.SourceId) ? item.SourceId : Guid.NewGuid().ToString();
                            var metadatas = new[] { new Dictionary<string, object> { { "text", item.SummaryCandidate ?? string.Empty }, { "sourceId", item.SourceId ?? string.Empty }, { "timestampUtc", DateTime.UtcNow } } };

                            await _chroma.UpsertEmbeddingsAsync(collectionId, new[] { id }, new[] { vec }, metadatas, cancellationToken).ConfigureAwait(false);

                            _logger.LogInformation("Intake processing: upserted embedding id={Id} into collection {CollectionName}", id, item.CollectionName);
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
    }
}