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
    private bool _disposed;

    public VertexAuthHandler(HttpMessageHandler? innerHandler = null)
        : base(innerHandler ?? new HttpClientHandler())
    {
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

            // Load or refresh GoogleCredential (ADC)
            _credential ??= await GoogleCredential.GetApplicationDefaultAsync(cancellationToken).ConfigureAwait(false);

            // Ensure the credential can produce an access token. If the credential is not scoped, request the cloud-platform scope.
            if (_credential.IsCreateScopedRequired)
            {
                _credential = _credential.CreateScoped(new[] { "https://www.googleapis.com/auth/cloud-platform" });
            }

            // Request an access token. The underlying implementation will refresh as needed.
            var token = await ((ITokenAccess)_credential).GetAccessTokenForRequestAsync(null, cancellationToken).ConfigureAwait(false);

            // GoogleCredential does not always expose the expiry; however, when using GetAccessTokenForRequestAsync
            // the library may not provide expiry metadata. Therefore we set a conservative expiry to 1 hour from now,
            // which matches Google's typical short-lived access token lifetime for ADC. We subtract a safety margin.
            var conservativeLifetime = TimeSpan.FromMinutes(60) - TimeSpan.FromMinutes(1);

            _accessToken = token;
            _accessTokenExpiry = DateTimeOffset.UtcNow.Add(conservativeLifetime);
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
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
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