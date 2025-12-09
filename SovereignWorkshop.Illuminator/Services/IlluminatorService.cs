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
            var imageBytes = await httpClient.GetByteArrayAsync(fileUrl);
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
                            { "model", _visionModelName ?? "Qwen3-VL-4B-Q5_K_M.gguf" }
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
