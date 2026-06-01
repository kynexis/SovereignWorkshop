using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Librarian.Services
{
    /// <summary>
    /// Calls the dedicated reranker HTTP endpoint to score chunks.
    /// Falls back to simple TF-IDF-like keyword overlap scoring if the reranker is unavailable.
    /// </summary>
    public class RerankerService : IRerankerService
    {
        private readonly HttpClient _http;
        private readonly ILogger<RerankerService> _logger;
        private readonly string _endpoint;

        public RerankerService(IHttpClientFactory httpClientFactory, IConfiguration configuration, ILogger<RerankerService> logger)
        {
            _http = httpClientFactory.CreateClient("Reranker") ?? throw new ArgumentNullException(nameof(httpClientFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _endpoint = configuration.GetValue<string>("TEI:RerankerEndpoint") ?? "http://localhost:8083";
        }

        public async Task<List<RerankResult>> RerankAsync(
        string query,
        List<string> chunks,
        int? topK = null,
        CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query) || chunks == null || !chunks.Any())
            {
                return new List<RerankResult>();
            }

            try
            {
                // Build payload targeting BOTH TEI ("texts") and Infinity ("documents") 
                // to prevent API parsing exceptions on either backend
                var requestPayload = new
                {
                    query = query.Trim(),
                    texts = chunks.Select(c => c?.Trim() ?? string.Empty).ToArray(),       // For TEI
                    documents = chunks.Select(c => c?.Trim() ?? string.Empty).ToArray(),   // For Infinity
                    truncate = false 
                };

                var json = JsonSerializer.Serialize(requestPayload, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var response = await _http.PostAsync($"{_endpoint}/rerank", content, cancellationToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Reranker returned status {Status}; falling back to keyword scoring.", response.StatusCode);
                    return FallbackKeywordRerank(query, chunks, topK);
                }

                var responseJson = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var results = new List<RerankResult>();

                try
                {
                    using var doc = JsonDocument.Parse(responseJson);
                    JsonElement rootArray;

                    // Check if it's Infinity style (wrapped in an object with a "results" key)
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("results", out var resultsElem))
                    {
                        rootArray = resultsElem;
                    }
                    // Check if it's TEI style (directly a JSON Array)
                    else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        rootArray = doc.RootElement;
                    }
                    else
                    {
                        _logger.LogDebug("Reranker response format unknown; falling back.");
                        return FallbackKeywordRerank(query, chunks, topK);
                    }

                    int idx = 0;
                    foreach (var item in rootArray.EnumerateArray())
                    {
                        var index = item.TryGetProperty("index", out var idxElem) ? idxElem.GetInt32() : idx;
                        
                        // Read "score" (TEI) or "relevance_score" (Infinity)
                        double score = 0.0;
                        if (item.TryGetProperty("score", out var scoreElem))
                        {
                            score = scoreElem.GetDouble();
                        }
                        else if (item.TryGetProperty("relevance_score", out var relScoreElem))
                        {
                            score = relScoreElem.GetDouble();
                        }

                        var text = chunks.ElementAtOrDefault(index) ?? string.Empty;

                        results.Add(new RerankResult
                        {
                            Index = index,
                            Text = text,
                            Score = score
                        });
                        idx++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to parse reranker response; falling back to keyword scoring.");
                    return FallbackKeywordRerank(query, chunks, topK);
                }

                // Sort by score descending
                results = results.OrderByDescending(r => r.Score).ToList();

                // Apply topK
                if (topK.HasValue && topK.Value < results.Count)
                {
                    results = results.Take(topK.Value).ToList();
                }

                _logger.LogDebug("Reranker returned {Count} results for query '{Query}'", results.Count, query.Substring(0, Math.Min(50, query.Length)));
                return results;
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Reranker HTTP request failed; falling back to keyword scoring.");
                return FallbackKeywordRerank(query, chunks, topK);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during reranking.");
                return FallbackKeywordRerank(query, chunks, topK);
            }
        }

        /// <summary>
        /// Fallback scoring using simple keyword overlap when the reranker service is unavailable.
        /// Scores each chunk by the number of query terms that appear in the chunk.
        /// </summary>
        private List<RerankResult> FallbackKeywordRerank(string query, List<string> chunks, int? topK)
        {
            var normalizedQuery = query.ToLowerInvariant()
                .Replace("-", " ");
            var queryTerms = normalizedQuery
                .Where(c => char.IsLetterOrDigit(c) || c == ' ')
                .ToArray();
            var queryTermsStr = new string(queryTerms);
            var terms = queryTermsStr.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Distinct()
                .ToHashSet();

            var termCount = terms.Count;
            var results = new List<RerankResult>();
            for (int i = 0; i < chunks.Count; i++)
            {
                var chunkLower = (chunks[i] ?? string.Empty).ToLowerInvariant();
                double score = termCount > 0
                    ? terms.Count(t => chunkLower.Contains(t)) / termCount
                    : 0.0;

                results.Add(new RerankResult
                {
                    Index = i,
                    Text = chunks[i] ?? string.Empty,
                    Score = score
                });
            }

            results = results.OrderByDescending(r => r.Score).ToList();

            if (topK.HasValue && topK.Value < results.Count)
            {
                results = results.Take(topK.Value).ToList();
            }

            return results;
        }
    }
}