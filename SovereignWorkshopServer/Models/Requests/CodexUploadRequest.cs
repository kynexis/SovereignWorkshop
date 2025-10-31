using Microsoft.AspNetCore.Http;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshopServer.Models.Requests;

public class CodexUploadRequest
{
    [Required]
    public required IFormFile File { get; set; }

    [Required]
    public required string CollectionName { get; set; }
    [Required]
    public required int Dimension { get; set; }
}
