using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Core.Clients
{
    public class LibrarianClient : ILibrarianClient
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly ILogger<LibrarianClient> _logger;

        public LibrarianClient(IHttpClientFactory httpFactory, ILogger<LibrarianClient> logger)
        {
            _httpFactory = httpFactory;
            _logger = logger;
        }

        private HttpClient RetrieveClient => _httpFactory.CreateClient("Librarian.Retrieve");
        private HttpClient IntakeClient => _httpFactory.CreateClient("Librarian.Intake");

        public async Task<RetrieveResponse?> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default)
        {
            var resp = await RetrieveClient.PostAsJsonAsync("/api/v1/retrieve", request, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Librarian Retrieve returned non-success {StatusCode}", resp.StatusCode);
                return null;
            }
            return await resp.Content.ReadFromJsonAsync<RetrieveResponse>(cancellationToken: cancellationToken);
        }

        public async Task<HttpResponseMessage> IntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default)
        {
            return await IntakeClient.PostAsJsonAsync("/api/v1/intake", request, cancellationToken);
        }

        public async Task<HttpResponseMessage> HealthCheckAsync(CancellationToken cancellationToken = default)
        {
            return await RetrieveClient.GetAsync("/api/v1/health", cancellationToken);
        }

        public async Task<List<CollectionInfoDto>> ListCollectionsAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                // GET /api/v1/collections - Librarian's collection listing endpoint
                var resp = await RetrieveClient.GetAsync("/api/v1/collections", cancellationToken)
                    .ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Librarian ListCollections returned non-success {StatusCode}", resp.StatusCode);
                    return new List<CollectionInfoDto>();
                }

                var list = await resp.Content
                    .ReadFromJsonAsync<List<CollectionInfoDto>>(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                return list ?? new List<CollectionInfoDto>();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Librarian ListCollections failed.");
                return new List<CollectionInfoDto>();
            }
        }

        // Trigger the remote Librarian admin bulk-embed endpoint for a collection.
        // This is a convenience wrapper that posts to the admin embed endpoint and returns the HttpResponseMessage.
        public async Task<HttpResponseMessage> TriggerEmbedCollectionAsync(string collectionName,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
                throw new ArgumentException("collectionName is required", nameof(collectionName));

            // POST /api/v1/admin/embed-collection?collectionName=...
            var url = $"/api/v1/admin/embed-collection?collectionName={Uri.EscapeDataString(collectionName)}";
            try
            {
                var resp = await IntakeClient.PostAsync(url, null, cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("TriggerEmbedCollectionAsync: remote embed returned {Status}", resp.StatusCode);
                }

                return resp;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TriggerEmbedCollectionAsync failed for {Collection}", collectionName);
                throw;
            }
        }

        public async Task<HttpResponseMessage> IntakeSessionSummaryAsync(SessionSummaryIntakeRequest request, CancellationToken cancellationToken = default)
        {
            return await IntakeClient.PostAsJsonAsync("/api/v1/intake/session-summary", request, cancellationToken);
        }

        public async Task<HttpResponseMessage> DeleteSessionCollectionAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                throw new ArgumentException("sessionId is required", nameof(sessionId));

            return await IntakeClient.PostAsJsonAsync(
                "/api/v1/intake/delete-session-collection",
                new SessionCollectionDeleteRequest(sessionId),
                cancellationToken);
        }

        public async Task<HttpResponseMessage> IntakeArchiveVolumeAsync(ArchiveVolumeDto volume, CancellationToken cancellationToken = default)
        {
            return await IntakeClient.PostAsJsonAsync("/api/v1/archive-volume", volume, cancellationToken);
        }
    }
}