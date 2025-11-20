namespace SovereignWorkshop.Core.Models.Librarian
{
    public class RetrieveResponse
    {
        public List<string> Contexts { get; set; } = new List<string>();
        public string? CollectionName { get; set; }
    }
}