using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Weaver;

namespace SovereignWorkshop.Server.Controllers
{
    [ApiController]
    [Route("api/v1/migration")]
    public class MigrationController : ControllerBase
    {
        private readonly IBatchProcessor _batchProcessor;
        private readonly ILogger<MigrationController> _logger;
        private static readonly ConcurrentDictionary<string, OperationStatusDto> _operations = new();

        public MigrationController(IBatchProcessor batchProcessor, ILogger<MigrationController> logger)
        {
            _batchProcessor = batchProcessor ?? throw new ArgumentNullException(nameof(batchProcessor));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        [HttpPost("batch")]
        public async Task<IActionResult> StartBatchMigration([FromBody] MigrationRequest request, CancellationToken ct)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Content))
                return BadRequest("Missing migration content.");

            var opId = Guid.NewGuid().ToString();
            var op = new OperationStatusDto { OperationId = opId, State = "Queued", PercentComplete = 0, Message = "Queued" };
            _operations[opId] = op;

            // Start background work (fire-and-forget but update the operation store)
            _ = Task.Run(async () =>
            {
                _operations[opId] = op with { State = "Running", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Started" };
                var result = await _batchProcessor.StartMigrationAsync(request.Content, request.CollectionNameHint, CancellationToken.None).ConfigureAwait(false);
                _operations[opId] = result;
            });

            return AcceptedAtAction(nameof(GetStatus), new { id = opId }, op);
        }

        [HttpGet("status/{id}")]
        public IActionResult GetStatus(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return BadRequest();
            if (_operations.TryGetValue(id, out var op)) return Ok(op);
            return NotFound();
        }

        public record MigrationRequest(string Content, string? CollectionNameHint);
    }
}