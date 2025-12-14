using System.Text.Json.Serialization;

namespace SovereignWorkshop.Core.Models.Librarian
{
    public class RetrieveRequest
    {
        public string Query { get; set; } = string.Empty;

        [Obsolete("Use CollectionNames instead to support multi-collection queries.")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CollectionName { get; set; }
        
        public List<string> CollectionNames { get; set; } = new();

        public int TopK { get; set; } = 5;
        public double? MinRelevanceScore { get; set; }
    }
}