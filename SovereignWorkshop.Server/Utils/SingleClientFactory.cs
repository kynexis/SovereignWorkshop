namespace SovereignWorkshop.Server.Utils;

// Very small IHttpClientFactory that creates a named client using RefreshingAuthHandler.
public sealed class SingleClientFactory : IHttpClientFactory
{
    private readonly HttpClient _client;
    public SingleClientFactory(DelegatingHandler handler, string baseAddress = "", TimeSpan? timeout = null)
    {
        // Create HttpClient with our handler chain
        var http = new HttpClient(handler, disposeHandler: true);
        if (timeout.HasValue)
        {
            http.Timeout = timeout.Value;
        }
        if (!string.IsNullOrEmpty(baseAddress))
        {
            if (Uri.TryCreate(baseAddress, UriKind.Absolute, out var baseUri))
                http.BaseAddress = baseUri;
        }
        _client = http;
    }
    public HttpClient CreateClient(string name) => _client;
}
