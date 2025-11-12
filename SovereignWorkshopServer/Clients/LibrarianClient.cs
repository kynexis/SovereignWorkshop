using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Librarian.Models;

namespace SovereignWorkshopServer.Clients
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
    }
}