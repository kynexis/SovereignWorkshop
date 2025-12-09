using System.Text.Json;
using SovereignWorkshop.Core.Clients;

namespace SovereignWorkshop.Server.Clients;

public class IlluminatorClient : IIlluminatorClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<IlluminatorClient> _logger;

    public IlluminatorClient(HttpClient httpClient, ILogger<IlluminatorClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<string?> DescribeUrlAsync(string fileUrl)
    {
        try
        {
            var requestBody = new { fileUrl };
            var response = await _httpClient.PostAsJsonAsync("api/v1/describe", requestBody);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Illuminator service returned a non-success status code {StatusCode} for URL {FileUrl}", response.StatusCode, fileUrl);
                return null;
            }

            var responseBody = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (responseBody.TryGetProperty("description", out var descriptionElement))
            {
                return descriptionElement.GetString();
            }

            _logger.LogWarning("Illuminator service response did not contain a 'description' field for URL {FileUrl}", fileUrl);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to call Illuminator service for URL: {FileUrl}", fileUrl);
            return null;
        }
    }
}