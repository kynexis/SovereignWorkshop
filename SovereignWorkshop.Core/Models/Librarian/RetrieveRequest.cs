namespace SovereignWorkshop.Core.Models.Librarian
{
    public class RetrieveRequest
    {
        public string Query { get; set; } = string.Empty;
        public string? CollectionName { get; set; }
        public int TopK { get; set; } = 5;
        public double? MinRelevanceScore { get; set; }
    }
}