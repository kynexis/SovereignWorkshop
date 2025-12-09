using System.Net.Http.Headers;
using System.Net.Http.Json;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Illuminator;

namespace SovereignWorkshop.Server.Clients;

public class IlluminatorClient : IIlluminatorClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<IlluminatorClient> _logger;

    public IlluminatorClient(HttpClient httpClient, ILogger<IlluminatorClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<FileReference> UploadFileAndDescribeAsync(Stream fileStream, string fileName)
    {
        _logger.LogInformation("Uploading file {FileName} to Illuminator service for description.", fileName);

        using var content = new MultipartFormDataContent();
        content.Add(new StreamContent(fileStream), "file", fileName);

        var response = await _httpClient.PostAsync("api/Upload", content);
        response.EnsureSuccessStatusCode();

        var fileReference = await response.Content.ReadFromJsonAsync<FileReference>();

        if (fileReference == null)
        {
            var responseBody = await response.Content.ReadAsStringAsync();
            _logger.LogError("Illuminator service returned null or invalid FileReference for {FileName}. Response: {ResponseBody}", fileName, responseBody);
            throw new InvalidOperationException($"Illuminator service failed to return a valid file reference for {fileName}.");
        }

        _logger.LogInformation("File {FileName} uploaded and described. Description: {Description}", fileName, fileReference.Description);
        return fileReference;
    }
}
