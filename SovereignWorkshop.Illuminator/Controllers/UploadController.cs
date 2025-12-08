using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Illuminator.Services;

namespace SovereignWorkshop.Illuminator.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UploadController : ControllerBase
{
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<UploadController> _logger;
    private readonly IIlluminatorService _illuminatorService;

    public UploadController(IWebHostEnvironment environment, ILogger<UploadController> logger, IIlluminatorService illuminatorService)
    {
        _environment = environment;
        _logger = logger;
        _illuminatorService = illuminatorService;
    }

    [HttpPost]
    public async Task<ActionResult<FileReference>> UploadFile(IFormFile file)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest("No file uploaded.");
        }

        try
        {
            var uploadsFolder = Path.Combine(_environment.WebRootPath, "uploads");
            if (!Directory.Exists(uploadsFolder))
            {
                Directory.CreateDirectory(uploadsFolder);
            }

            var uniqueFileName = Guid.NewGuid().ToString() + "_" + file.FileName;
            var filePath = Path.Combine(uploadsFolder, uniqueFileName);

            await using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                await file.CopyToAsync(fileStream);
            }

            var fileUrl = $"{Request.Scheme}://{Request.Host}/uploads/{uniqueFileName}";
            _logger.LogInformation("File uploaded: {FileName} to {FileUrl}", uniqueFileName, fileUrl);

            // Describe the image using the IlluminatorService
            var description = await _illuminatorService.DescribeImageAsync(filePath);
            _logger.LogInformation("Image description generated: {Description}", description);

            return Ok(new FileReference(uniqueFileName, fileUrl, description));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading file.");
            return StatusCode(500, "Internal server error during file upload.");
        }
    }
}
