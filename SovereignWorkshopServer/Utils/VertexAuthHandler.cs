using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Google.Apis.Auth.OAuth2;

namespace SovereignWorkshopServer.Utils;

/// <summary>
/// DelegatingHandler that ensures an up-to-date Google access token (ADC) is attached to outgoing requests.
/// Intended to be inserted into the HttpClient pipeline used for Vertex AI calls when using Application Default Credentials.
/// The handler caches the token and refreshes it proactively when it's close to expiration.
/// </summary>
public class VertexAuthHandler : DelegatingHandler, IDisposable
{
    // Minimum remaining lifetime required before we consider the token still valid.
    // If the token has less than this remaining, we will refresh proactively.
    private static readonly TimeSpan MinimumTokenLifetime = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
    private GoogleCredential? _credential;
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpiry = DateTimeOffset.MinValue;
    private readonly ILogger<VertexAuthHandler>? _logger;
    private bool _disposed;

    public VertexAuthHandler(HttpMessageHandler? innerHandler = null, ILogger<VertexAuthHandler>? logger = null)
        : base()
    {
        _logger = logger;
    }

    /// <summary>
    /// Acquires a current access token, refreshing ADC credential if necessary.
    /// </summary>
    private async Task EnsureValidAccessTokenAsync(CancellationToken cancellationToken)
    {
        // Fast-path: if we have a token and it's sufficiently far from expiry, return.
        if (!string.IsNullOrEmpty(_accessToken) && _accessTokenExpiry - DateTimeOffset.UtcNow > MinimumTokenLifetime)
        {
            return;
        }

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-check after acquiring semaphore to avoid redundant refreshes.
            if (!string.IsNullOrEmpty(_accessToken) && _accessTokenExpiry - DateTimeOffset.UtcNow > MinimumTokenLifetime)
            {
                return;
            }

            _logger?.LogDebug("VertexAuthHandler: acquiring ADC credential and access token.");

            // Load or refresh GoogleCredential (ADC)
            _credential ??= await GoogleCredential.GetApplicationDefaultAsync(cancellationToken).ConfigureAwait(false);

            // Ensure the credential can produce an access token. If the credential is not scoped, request the cloud-platform scope.
            if (_credential.IsCreateScopedRequired)
            {
                _credential = _credential.CreateScoped(new[] { "https://www.googleapis.com/auth/cloud-platform" });
            }

            // Request an access token. The underlying implementation will refresh as needed.
            var token = await ((ITokenAccess)_credential).GetAccessTokenForRequestAsync(null, cancellationToken).ConfigureAwait(false);

            var conservativeLifetime = TimeSpan.FromMinutes(60) - TimeSpan.FromMinutes(1);

            _accessToken = token;
            _accessTokenExpiry = DateTimeOffset.UtcNow.Add(conservativeLifetime);

            _logger?.LogInformation("VertexAuthHandler: obtained access token; expires at {ExpiryUtc}", _accessTokenExpiry.UtcDateTime);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VertexAuthHandler));

        // Ensure we have a valid access token before sending the request.
        await EnsureValidAccessTokenAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(_accessToken))
        {
            // Replace / set the Authorization header for this request.
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            _logger?.LogDebug("VertexAuthHandler: attached Authorization header for request {Method} {Uri}", request.Method, request.RequestUri);
        }
        else
        {
            _logger?.LogWarning("VertexAuthHandler: no access token available for request {Method} {Uri}", request.Method, request.RequestUri);
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        // Optional: if we receive 401, clear cached token and log for diagnostics (do not loop infinitely)
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            _logger?.LogWarning("VertexAuthHandler: received 401 for {Uri}. Clearing cached token to force refresh on next request.", request.RequestUri);
            _accessToken = null;
            _accessTokenExpiry = DateTimeOffset.MinValue;
        }

        return response;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _semaphore.Dispose();
            _disposed = true;
        }

        base.Dispose(disposing);
    }
}