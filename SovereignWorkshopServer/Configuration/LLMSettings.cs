namespace SovereignWorkshopServer.Configuration
{
    public class LLMSettings
    {
        public bool UseLocalLLM { get; set; }
        public string? LocalLLMEndpoint { get; set; }
        public string? LocalLLMModelName { get; set; }
        public bool UseLocalEmbedding { get; set; }
        public string? LocalEmbeddingModelName { get; set; }
        public bool UseGemini { get; set; }
        public bool UseVertexAI { get; set; }
        public string? GeminiApiKey { get; set; }
        public string? GeminiModelName { get; set; }
    }
}
