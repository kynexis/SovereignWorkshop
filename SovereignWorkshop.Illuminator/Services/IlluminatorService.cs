using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Illuminator.Services;

public class IlluminatorService : IIlluminatorService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILLMClient _llmClient;
    private readonly ILogger<IlluminatorService> _logger;
    private readonly string? _visionModelName;

    public IlluminatorService(IHttpClientFactory httpClientFactory, ILLMClient llmClient, IConfiguration configuration, ILogger<IlluminatorService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _llmClient = llmClient;
        _logger = logger;
        _visionModelName = configuration["LlamaServer:Illuminator:VisionModel"];
    }

    public async Task<string> DescribeImageFromUrlAsync(string fileUrl)
    {
        _logger.LogInformation("Attempting to describe image from URL: {FileUrl}", fileUrl);

        try
        {
            using var httpClient = _httpClientFactory.CreateClient();

            // Try primary URL, but be resilient: attempt normalization / fallback in case of encoded segments or mismatched host paths.
            HttpResponseMessage? resp = null;

            // Helper to attempt GET and return response (or null if request fails)
            async Task<HttpResponseMessage?> TryGetAsync(string url)
            {
                try
                {
                    var r = await httpClient.GetAsync(url).ConfigureAwait(false);
                    return r;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "HTTP GET to {Url} failed during DescribeImageFromUrlAsync attempt.", url);
                    return null;
                }
            }

            // 1) Primary attempt: original URL
            resp = await TryGetAsync(fileUrl).ConfigureAwait(false);

            // 2) If primary failed or returned non-success, try unescaping only the path segment (fix encoded slashes like %2F)
            if (resp == null || !resp.IsSuccessStatusCode)
            {
                try
                {
                    var u = new Uri(fileUrl);
                    var unescapedPath = Uri.UnescapeDataString(u.AbsolutePath);
                    var builder = new UriBuilder(u) { Path = unescapedPath };
                    var normalized = builder.Uri.ToString();

                    _logger.LogDebug("Primary URL failed; attempting normalized path URL: {NormalizedUrl}", normalized);
                    resp = await TryGetAsync(normalized).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to normalize URL path for {FileUrl}", fileUrl);
                }
            }

            // 3) If still not successful and we have a configured base, try fallback to /uploads/<filename> on the configured base
            if ((resp == null || !resp.IsSuccessStatusCode) && _llmClient != null)
            {
                // Try to build a fallback using configuration value if available.
                try
                {
                    // We attempt to get a configured base from environment/configuration via the LLM client's configuration if available.
                    // As a fallback, try the well-known config key "Illuminator:BaseUrl" from environment variables
                    var fallbackBase = Environment.GetEnvironmentVariable("Illuminator:BaseUrl") ??
                                       Environment.GetEnvironmentVariable("ILLUMINATOR_BASEURL");

                    if (!string.IsNullOrWhiteSpace(fallbackBase))
                    {
                        var lastSegment = Path.GetFileName(new Uri(fileUrl).LocalPath);
                        var fallbackUrl = $"{fallbackBase.TrimEnd('/')}/uploads/{Uri.EscapeDataString(lastSegment)}";
                        _logger.LogDebug("Attempting fallback uploads URL: {FallbackUrl}", fallbackUrl);
                        resp = await TryGetAsync(fallbackUrl).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to construct fallback uploads URL for {FileUrl}", fileUrl);
                }
            }

            if (resp == null)
            {
                throw new HttpRequestException($"Failed to GET image from URL (no response): {fileUrl}");
            }

            resp.EnsureSuccessStatusCode();

            var imageBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var base64Image = Convert.ToBase64String(imageBytes);

            var request = new LLMRequest
            {
                History = new List<LLMMessage>
                {
                    new LLMMessage
                    {
                        Role = "user",
                        Content = $"Describe this image in detail.\n[image:{base64Image}]"
                    }
                },
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        Stream = false,
                        MaxTokens = 2048, // Generous token limit for description
                        Metadata = new Dictionary<string, string>
                        {
                            // Ensure we use the configured vision model
                            { "model", _visionModelName ?? "Qwen3-VL-4B-Q6_K.gguf" }
                        }
                    }
                }
            };

            var response = await _llmClient.GetResponseAsync(request);

            if (string.IsNullOrWhiteSpace(response.Content))
            {
                _logger.LogWarning("Vision model returned an empty or null description for {FileUrl}", fileUrl);
                return string.Empty;
            }

            _logger.LogInformation("Successfully generated description for {FileUrl}", fileUrl);
            return response.Content;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to describe image from URL: {FileUrl}", fileUrl);
            throw;
        }
    }
}
