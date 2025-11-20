using Microsoft.AspNetCore.Http;

namespace SovereignWorkshop.Core.Models.Librarian
{
    public class SeedFileRequest
    {
        // Either provide a file upload...
        public IFormFile? File { get; set; }

        // ...or a server-side path (one of the two is required)
        public string? ServerPath { get; set; }

        // Optional: target collection/book name to seed into
        public string? CollectionName { get; set; }
    }
}