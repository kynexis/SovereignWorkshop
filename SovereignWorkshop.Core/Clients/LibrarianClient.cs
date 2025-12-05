using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Models.Librarian;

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
    }
}