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
        private readonly HttpClient _http;
        private readonly ILogger<LibrarianClient> _logger;

        public LibrarianClient(HttpClient http, ILogger<LibrarianClient> logger)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _logger = logger;
        }

        public async Task<RetrieveResponse?> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default)
        {
            var resp = await _http.PostAsJsonAsync("/api/v1/retrieve", request, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Librarian Retrieve returned non-success {StatusCode}", resp.StatusCode);
                return null;
            }

            return await resp.Content.ReadFromJsonAsync<RetrieveResponse>(cancellationToken: cancellationToken);
        }

        public async Task<HttpResponseMessage> IntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default)
        {
            // returns the raw response (expecting 202 Accepted)
            return await _http.PostAsJsonAsync("/api/v1/intake", request, cancellationToken);
        }

        public async Task<HttpResponseMessage> HealthCheckAsync(CancellationToken cancellationToken = default)
        {
            return await _http.GetAsync("/api/v1/health", cancellationToken);
        }
    }
}