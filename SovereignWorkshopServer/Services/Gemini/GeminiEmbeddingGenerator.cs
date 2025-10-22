using Google.Apis.Auth.OAuth2;
using Mscc.GenerativeAI;
using Microsoft.Extensions.AI;
using SovereignWorkshopServer.Utils.SharedUtils; // Updated using statement for AbstractionMapper and RefreshingAuthHandler
using SovereignWorkshopServer.Utils; // Updated using statement for SingleClientFactory
using static SovereignWorkshopServer.WorkshopConstants; // Added using static

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class GeminiEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private const string ProviderName = "gemini";

    /// <summary>
    /// Gets the Gemini model that is used to communicate with.
    /// </summary>
    private GenerativeModel _client;

    /// <summary>
    /// Gets the metadata information associated with the embedding generator,
    /// including the provider name, capabilities, and model details.
    /// </summary>
    public EmbeddingGeneratorMetadata Metadata { get; }

    /// <summary>
    /// Creates an instance of the Gemini API client using Google AI Studio API key with VertexAI fallback.
    /// If apiKey is provided (or WorkshopConstants.GeminiApiKey is set), GoogleAI will be used first.
    /// If GoogleAI is not available or apiKey is not provided, VertexAI will be attempted using projectId/region
    /// (falling back to WorkshopConstants.GcpProjectId/WorkshopConstants.GcpRegion).
    /// </summary>
    /// <param name="apiKey">Optional API key provided by Google AI Studio (may be null).</param>
    /// <param name="projectId">Optional GCP project id to use for VertexAI fallback.</param>
    /// <param name="region">Optional region to use for VertexAI fallback.</param>
    /// <param name="model">Model to use.</param>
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
                Metadata = new(ProviderName, null, chosenModel);
                Console.WriteLine(
                    $"[DEBUG] GeminiEmbeddingGenerator created using GoogleAI apiKey. Model={chosenModel}");
                return;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"[DEBUG] GoogleAI initialization failed: {e.Message}");
        }

        // GoogleAI not used/failed -> attempt VertexAI fallback
        var effectiveProject = projectId ?? GcpProjectId;
        var effectiveRegion = region ?? GcpRegion;

        if (!string.IsNullOrWhiteSpace(effectiveProject))
        {
            try
            {
                // Build and pass the same SingleClientFactory (with RefreshingAuthHandler) that you use elsewhere
                IHttpClientFactory? customFactory = null;
                var googleCred =
                    GoogleCredential.GetApplicationDefault(); // or reuse a cached credential if you saved one
                if (googleCred != null)
                {
                    var handler = new RefreshingAuthHandler(googleCred);
                    customFactory = new SingleClientFactory(handler);
                }

                // Pass factory into VertexAI ctor so GenerativeModel will use per-request refresh handler
                var genAi = customFactory != null
                    ? new VertexAI(projectId: effectiveProject, region: effectiveRegion, endpointId: null,
                        apiVersion: null, httpClientFactory: customFactory)
                    : new VertexAI(projectId: effectiveProject, region: effectiveRegion);

                _client = genAi.GenerativeModel(chosenModel);
                Metadata = new(ProviderName, null, chosenModel);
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

    /// <inheritdoc/>
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        var request = AbstractionMapper.ToGeminiEmbedContentRequest(values, options);

        // --- Apply embedding-specific options without modifying the shared AbstractionMapper ---
        if (options is not null)
        {
            // 1) TaskType: prefer strongly-typed value passed in AdditionalProperties["TaskType"]
            if (options.AdditionalProperties?.TryGetValue("TaskType", out var taskTypeObj) ?? false)
            {
                if (taskTypeObj is TaskType tt)
                {
                    request.TaskType = tt;
                }
                else
                {
                    var s = taskTypeObj?.ToString();
                    if (!string.IsNullOrWhiteSpace(s) &&
                        Enum.TryParse<TaskType>(s, ignoreCase: true, out var parsed))
                    {
                        request.TaskType = parsed;
                    }
                }
            }

            // 2) OutputDimensionality: prefer EmbeddingGenerationOptions.Dimensions, fallback to AdditionalProperties["OutputDimensionality"]
            if (options.Dimensions.HasValue)
            {
                request.OutputDimensionality = options.Dimensions.Value;
            }
            else if (options.AdditionalProperties?.TryGetValue("OutputDimensionality", out var outDimObj) ?? false)
            {
                if (outDimObj is int idi) request.OutputDimensionality = idi;
                else
                {
                    var s = outDimObj?.ToString();
                    if (int.TryParse(s, out var parsedInt)) request.OutputDimensionality = parsedInt;
                }
            }
        }
        
        // IMPORTANT: GenerativeModel already carries the model in the request path.
        // Clear body model to avoid "oneof '_model' is already set. Cannot set 'model'".
        try { request.Model = null; } catch { /* property may not exist on all versions */ }

        var response = await _client.EmbedContent(request, cancellationToken: cancellationToken);
        return AbstractionMapper.ToGeneratedEmbeddings(request, response);
    }

    /// <inheritdoc/>
    public object? GetService(Type serviceType, object? serviceKey)
        => serviceKey is null && serviceType?.IsInstanceOfType(this) is true ? this : null;

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
