namespace SovereignWorkshop.Core.Models.RAG;

public class VectorRecord
{
    public required string Id { get; set; }
    public required float[] Embedding { get; set; }
    public Dictionary<string, object>? Metadata { get; set; }
}
