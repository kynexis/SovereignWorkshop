namespace SovereignWorkshop.Core.Models.RAG;

public class RagOperationDto
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string UserQuery { get; set; } = string.Empty;
    public List<string> RawChunks { get; set; } = new();
    public string ProcessedContext { get; set; } = string.Empty;
}
