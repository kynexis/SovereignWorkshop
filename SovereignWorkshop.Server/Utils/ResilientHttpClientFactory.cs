using System.Net.Http;

namespace SovereignWorkshop.Server.Utils;

/// <summary>                                                                                                                                                                                                                                          │
/// A custom IHttpClientFactory that ignores the requested name and always returns a client                                                                                                                                                            │
/// configured with a specific name from the main IHttpClientFactory.                                                                                                                                                                                  │
/// This is used to inject a client with Polly policies into a library that doesn't support named clients.                                                                                                                                             │
/// </summary>                                                                                                                                                                                                                                         │
public class ResilientHttpClientFactory : IHttpClientFactory
{
    private readonly IHttpClientFactory _mainFactory;
    private readonly string _clientName;

    public ResilientHttpClientFactory(IHttpClientFactory mainFactory, string clientName)
    {
        _mainFactory = mainFactory;
        _clientName = clientName;
    }

    public HttpClient CreateClient(string name)
    {
        // Ignore the provided name and always create the client with our configured name                                                                                                                                                              │
        return _mainFactory.CreateClient(_clientName);
    }
}