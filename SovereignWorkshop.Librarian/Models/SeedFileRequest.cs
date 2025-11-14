using Microsoft.AspNetCore.Http;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Librarian.Models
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