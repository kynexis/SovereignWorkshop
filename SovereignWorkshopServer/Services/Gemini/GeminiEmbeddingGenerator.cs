using Google.Apis.Auth.OAuth2;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Utils.SharedUtils;
using SovereignWorkshopServer.Utils;
using static SovereignWorkshopServer.WorkshopConstants;

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class GeminiEmbeddingGenerator // : IEmbeddingGenerator<string, Embedding<float>> - Interface will be removed for now
{
    private const string ProviderName = "gemini";

    private GenerativeModel _client;

    public GeminiEmbeddingGenerator(string? apiKey = null, string? projectId = null, string? region = null,
        string model = TextEmbeddingModel)
    {
        var chosenModel = model;

        try
        {
            var effectiveApiKey = !string.IsNullOrWhiteSpace(apiKey) ? apiKey : GeminiApiKey;
            if (!string.IsNullOrWhiteSpace(effectiveApiKey))
            {
                var genAi = new GoogleAI(effectiveApiKey);
                _client = genAi.GenerativeModel(chosenModel);
                Console.WriteLine(
                    $"[DEBUG] GeminiEmbeddingGenerator created using GoogleAI apiKey. Model={chosenModel}");
                return;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"[DEBUG] GoogleAI initialization failed: {e.Message}");
        }

        var effectiveProject = projectId ?? GcpProjectId;
        var effectiveRegion = region ?? GcpRegion;

        if (!string.IsNullOrWhiteSpace(effectiveProject))
        {
            try
            {
                IHttpClientFactory? customFactory = null;
                var googleCred =
                    GoogleCredential.GetApplicationDefault();
                if (googleCred != null)
                {
                    var handler = new RefreshingAuthHandler(googleCred);
                    customFactory = new SingleClientFactory(handler);
                }

                var genAi = customFactory != null
                    ? new VertexAI(projectId: effectiveProject, region: effectiveRegion, endpointId: null,
                        apiVersion: null, httpClientFactory: customFactory)
                    : new VertexAI(projectId: effectiveProject, region: effectiveRegion);

                _client = genAi.GenerativeModel(chosenModel);
                Console.WriteLine(
                    $"[DEBUG] GeminiEmbeddingGenerator created using VertexAI fallback. Project={effectiveProject}, Region={effectiveRegion}, Model={chosenModel}");
                return;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[DEBUG] VertexAI fallback failed: {e.Message}");
            }
        }
        else
        {
            Console.WriteLine("[DEBUG] No Gemini API key and no GCP project id available for VertexAI fallback.");
        }

        throw new InvalidOperationException(
            "Failed to initialize Gemini embedding client via API key or VertexAI fallback.");
    }

    public async Task<EmbedContentResponse> GenerateAsync(
        IEnumerable<string> values,
        TaskType? taskType = null,
        int? dimensions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        var request = new EmbedContentRequest(string.Join(" ", values))
        {
            TaskType = taskType,
            OutputDimensionality = dimensions
        };
        
        try { request.Model = null; } catch { /* property may not exist on all versions */ }

        var response = await _client.EmbedContent(request, cancellationToken: cancellationToken);
        return response;
    }

    public void Dispose()
    {
    }
}
