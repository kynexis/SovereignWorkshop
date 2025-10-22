using System.Net.Http.Headers;
using Google.Apis.Auth.OAuth2;

namespace SovereignWorkshopServer.Utils.SharedUtils;

// TODO: GetApplicationDefaultAsync is called in 2 places (ChatClient and EmbeddingGenerator). Call once, cache, reuse.

// DelegatingHandler that refreshes ADC token per-request and sets Authorization header.
public sealed class RefreshingAuthHandler(GoogleCredential? credential, HttpMessageHandler? inner = null)
    : DelegatingHandler(inner ?? new HttpClientHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            if (credential is ITokenAccess tokenAccess)
            {
                // Try-with-retry: small exponential backoff with jitter for transient failures when acquiring token.
                var maxAttempts = 3;
                var attempt = 0;
                var rand = new Random();
                string? token = null;
                while (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
                {
                    attempt++;
                    try
                    {
                        token = await tokenAccess.GetAccessTokenForRequestAsync(null, cancellationToken)
                            .ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(token))
                            break; // success
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    } // respect cancellation
                    catch (Exception ex) when (attempt < maxAttempts)
                    {
                        // log debug and retry after delay
                        Console.WriteLine($"[DEBUG] token acquisition attempt {attempt} failed: {ex.Message}");
                        // exponential backoff base 200ms, with jitter up to +150ms
                        var delayMs = (int)(Math.Pow(2, attempt) * 100) + rand.Next(0, 150);
                        try
                        {
                            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            break;
                        }
                    }
                    catch
                    {
                        // final failure - break and allow request to proceed (it will likely fail)
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(token))
                {
                    // Ensure we set the Authorization header each time so any SDK-level caching of the header is bypassed.
                    request.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", token);
                }
                else
                {
                    Console.WriteLine("[DEBUG] RefreshingAuthHandler: unable to acquire token after retries.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Do not throw here — let the underlying request fail normally if token refresh fails.
            Console.WriteLine($"[DEBUG] RefreshingAuthHandler failed to acquire token: {ex.Message}");
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
