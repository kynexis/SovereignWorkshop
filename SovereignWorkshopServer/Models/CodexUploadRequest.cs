using Microsoft.AspNetCore.Http;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshopServer.Models;

public class CodexUploadRequest
{
    [Required]
    public IFormFile File { get; set; }

    [Required]
    public string CollectionName { get; set; }
}
