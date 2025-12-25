// Language: csharp
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Weaver.Api.Controllers
{
    [ApiController]
    [Route("api/v1/weaver")]
    public class BatchController : ControllerBase
    {
        private readonly IBatchProcessor _batchProcessor;
        private readonly ILogger<BatchController> _logger;

        public BatchController(IBatchProcessor batchProcessor, ILogger<BatchController> logger)
        {
            _batchProcessor = batchProcessor ?? throw new ArgumentNullException(nameof(batchProcessor));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        [HttpPost("migration")]
        [RequestSizeLimit(1_000_000_000)]
        public async Task<IActionResult> PostMigration([FromForm] MigrationUploadRequest request, CancellationToken cancellationToken)
        {
            if (request == null) return BadRequest("Missing request.");
            if (request.File == null || request.File.Length == 0) return BadRequest("Missing file upload.");

            // Read file content into string (same behavior as the server previously)
            using var ms = new MemoryStream();
            await request.File.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            ms.Position = 0;
            using var sr = new StreamReader(ms);
            var content = await sr.ReadToEndAsync().ConfigureAwait(false);

            var result = await _batchProcessor.StartMigrationAsync(content, request.CollectionNameHint, cancellationToken).ConfigureAwait(false);
            return Ok(result);
        }

        public class MigrationUploadRequest
        {
            [FromForm(Name = "file")] public IFormFile? File { get; set; }
            [FromForm(Name = "collectionNameHint")] public string? CollectionNameHint { get; set; }
        }
    }
}