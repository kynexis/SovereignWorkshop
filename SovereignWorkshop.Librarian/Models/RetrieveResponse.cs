using System.Collections.Generic;

namespace SovereignWorkshop.Librarian.Models
{
    public class RetrieveResponse
    {
        public List<string> Contexts { get; set; } = new List<string>();
        public string? CollectionName { get; set; }
    }
}