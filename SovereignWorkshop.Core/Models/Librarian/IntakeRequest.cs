namespace SovereignWorkshop.Core.Models.Librarian
{
    public class IntakeRequest
    {
        public string SummaryCandidate { get; set; } = string.Empty;
        public string? CollectionName { get; set; }
        public string? SourceId { get; set; }
        public string? MetadataJson { get; set; }
    }
}