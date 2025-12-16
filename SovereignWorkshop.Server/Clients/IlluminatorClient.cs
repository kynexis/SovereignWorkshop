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
    
    /// <summary>
    /// Uploads a file (stream) to the Illuminator service and returns the public file URL on success.
    /// Expects Illuminator to expose POST api/v1/upload that accepts multipart/form-data with "file".
    /// </summary>
    public async Task<string?> UploadAttachmentAsync(string localFilePath, CancellationToken ct = default)
    {
        try
        {
            // Guard
            if (!File.Exists(localFilePath))
            {
                _logger.LogWarning("Local file {LocalFilePath} not found when attempting upload to illuminator.", localFilePath);
                return null;
            }

            using var content = new MultipartFormDataContent();
            await using var fs = File.OpenRead(localFilePath);
            var fileName = Path.GetFileName(localFilePath);

            // Create stream content and set an explicit content-type header derived from the extension.
            var streamContent = new StreamContent(fs);

            // Simple mapping from extension -> mime. Extend as needed.
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            var mime = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".bmp" => "image/bmp",
                ".webp" => "image/webp",
                ".pdf" => "application/pdf",
                ".md" or ".markdown" => "text/markdown",
                ".txt" => "text/plain",
                ".html" or ".htm" => "text/html",
                ".json" => "application/json",
                _ => "application/octet-stream"
            };

            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mime);
            // Ensure filename is provided in the form-data content-disposition
            streamContent.Headers.ContentDisposition =
                new System.Net.Http.Headers.ContentDispositionHeaderValue("form-data")
                {
                    Name = "\"file\"",
                    FileName = $"\"{fileName}\""
                };

            _logger.LogDebug(
                "Uploading file to Illuminator: LocalPath={LocalFilePath}, FileName={FileName}, Mime={Mime}",
                localFilePath, fileName, mime);

            content.Add(streamContent, "file", fileName);

            var response = await _httpClient.PostAsync("api/v1/upload", content, ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Illuminator upload failed with status {StatusCode} for file {FileName}", response.StatusCode, fileName);
                return null;
            }

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct).ConfigureAwait(false);
            if (json.TryGetProperty("fileUrl", out var urlElement))
            {
                return urlElement.GetString();
            }

            _logger.LogWarning("Illuminator upload response did not contain 'fileUrl' for file {FileName}", fileName);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload attachment to Illuminator for file {LocalFilePath}", localFilePath);
            return null;
        }
    }
    
    /// <summary>
    /// When the Illuminator runs on the same host, return a validated local file URI that can be passed
    /// to DescribeUrlAsync. This keeps UploadAttachmentAsync available for remote-hosted scenarios.
    /// Returns a file:// absolute URI on success, null on failure.
    /// </summary>
    public Task<string?> GetLocalFileUriAsync(string localFilePath, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(localFilePath))
            {
                _logger.LogWarning("GetLocalFileUriAsync called with empty localFilePath.");
                return Task.FromResult<string?>(null);
            }

            var absolute = Path.GetFullPath(localFilePath);
            if (!File.Exists(absolute))
            {
                _logger.LogWarning("Local file {LocalFilePath} not found when constructing local file URI.", absolute);
                return Task.FromResult<string?>(null);
            }

            // Use file:// URI so services that accept URIs can handle it. If your Illuminator expects a plain absolute path,
            // change to `absolute` instead of `new Uri(absolute).AbsoluteUri`.
            var fileUri = new Uri(absolute).AbsoluteUri;
            _logger.LogDebug("GetLocalFileUriAsync returning {FileUri} for {LocalFilePath}", fileUri, absolute);
            return Task.FromResult<string?>(fileUri);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to construct local file URI for {LocalFilePath}", localFilePath);
            return Task.FromResult<string?>(null);
        }
    }
}