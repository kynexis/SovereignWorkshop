namespace SovereignWorkshopServer.Configuration;

public class OllamaOptions
{
    public string? Endpoint { get; set; }
    public string? EmbeddingModel { get; set; }
    public string? ChatModel { get; set; }
    public int? TimeoutSeconds { get; set; }
}