using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Weaver.Api.Controllers
{
    [ApiController]
    [Route("api/v1/weaver")]
    public class WeaverController : ControllerBase
    {
        private readonly ISummarizer _weaverSummarizer;
        private readonly ILibrarianClient _librarianClient;
        private readonly ILogger<WeaverController> _logger;

        public WeaverController(
            ISummarizer weaverSummarizer,
            ILibrarianClient librarianClient,
            ILogger<WeaverController> logger)
        {
            _weaverSummarizer = weaverSummarizer ?? throw new ArgumentNullException(nameof(weaverSummarizer));
            _librarianClient = librarianClient ?? throw new ArgumentNullException(nameof(librarianClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        // POST /api/v1/weaver/weave/volume
        // Accept either a JSON representation of ArchiveVolumeDto (with Lines) or raw JSONL text in the request body.
        // This endpoint will run the summarization/weave pipeline for the volume and then call Librarian.IntakeAsync as needed.
        [HttpPost("weave/volume")]
        [RequestSizeLimit(1_000_000_000)]
        public async Task<IActionResult> WeaveVolume(CancellationToken ct = default)
        {
            try
            {
                // Try to detect JSON body (ArchiveVolumeDto)
                using var sr = new StreamReader(Request.Body);
                var body = await sr.ReadToEndAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(body)) return BadRequest("Empty request body.");

                // Heuristic: if body starts with '[' or '{' treat as JSON; otherwise treat as JSONL lines.
                ArchiveVolumeDto? volumeDto = null;
                List<string> jsonLines = new();

                if (body.TrimStart().StartsWith("{") || body.TrimStart().StartsWith("["))
                {
                    try
                    {
                        // Try to parse as ArchiveVolumeDto
                        volumeDto = JsonSerializer.Deserialize<ArchiveVolumeDto>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (volumeDto != null && volumeDto.Lines != null && volumeDto.Lines.Any())
                        {
                            jsonLines = volumeDto.Lines.Select(l => l.JsonLine).ToList();
                        }
                    }
                    catch
                    {
                        // fallback to treating as JSONL text
                        jsonLines = body.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                    }
                }
                else
                {
                    jsonLines = body.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                }

                if (!jsonLines.Any()) return BadRequest("No archive lines found in request.");

                // Build a chunk string by concatenating lines (BatchProcessor behavior is to split further but WeaverSummarizer expects a chunk).
                // For simplicity here we call the weaver summarizer directly on a chunk comprised of joined lines.
                var joined = string.Join("\n", jsonLines);

                // Wrap as fake ServerMessage list for ISummarizer.SummarizeBatchAsync compatibility
                var fakeMessages = new List<ServerMessage>
                {
                    new()
                    {
                        SemanticRole = "user",
                        Contents = new List<ServerMessageContentPart>
                        {
                            new() { Text = joined }
                        }
                    }
                };

                var (summaryText, tokenCount) = await _weaverSummarizer.SummarizeBatchAsync(fakeMessages, volumeDto?.ConversationId, cancellationToken: ct).ConfigureAwait(false);

                // If summary produced, call Librarian intake
                if (!string.IsNullOrWhiteSpace(summaryText))
                {
                    var intake = new IntakeRequest
                    {
                        SummaryCandidate = summaryText,
                        CollectionName = !string.IsNullOrWhiteSpace(volumeDto?.ConversationId) ? $"weave-summary-{volumeDto!.ConversationId}" : $"weave-summary-{DateTime.UtcNow:yyyyMMddHHmmss}",
                        SourceId = volumeDto?.ConversationId
                    };

                    var resp = await _librarianClient.IntakeAsync(intake, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        _logger.LogWarning("WeaverController.WeaveVolume: Librarian intake returned {Status}", resp.StatusCode);
                        // still return the summary so the caller can decide (Server may log)
                    }
                }

                return Ok(new { Summary = summaryText, Tokens = tokenCount });
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("WeaveVolume cancelled.");
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WeaveVolume failed.");
                return StatusCode(500, "Weave failed.");
            }
        }

        // POST /api/v1/weaver/process-pending
        // Manually trigger weaving of a pending archive volume. Accepts ArchiveVolumeDto in request body.
        // The caller is responsible for fetching pending volumes from the Librarian and providing them here.
        [HttpPost("process-pending")]
        [RequestSizeLimit(1_000_000_000)]
        public async Task<IActionResult> ProcessPendingVolume([FromBody] ArchiveVolumeDto volume, CancellationToken ct = default)
        {
            if (volume == null || !volume.Lines.Any())
                return BadRequest("Volume with lines is required.");

            // Build history text from archive lines
            var jsonLines = volume.Lines.OrderBy(l => l.Sequence).Select(l => l.JsonLine).ToList();
            var joined = string.Join("\n", jsonLines);

            var fakeMessages = new List<ServerMessage>
            {
                new()
                {
                    SemanticRole = "user",
                    Contents = new List<ServerMessageContentPart>
                    {
                        new() { Text = joined }
                    }
                }
            };

            var (summaryText, tokenCount) = await _weaverSummarizer.SummarizeBatchAsync(fakeMessages, volume.ConversationId, cancellationToken: ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(summaryText))
            {
                var intake = new IntakeRequest
                {
                    SummaryCandidate = summaryText,
                    CollectionName = !string.IsNullOrWhiteSpace(volume.ConversationId) ? $"weave-summary-{volume.ConversationId}" : $"weave-summary-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    SourceId = volume.ConversationId
                };

                var resp = await _librarianClient.IntakeAsync(intake, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("ProcessPendingVolume: Librarian intake returned {Status}", resp.StatusCode);
                }
            }

            return Ok(new { VolumeId = volume.Id, Summary = summaryText, Tokens = tokenCount });
        }
    }
}