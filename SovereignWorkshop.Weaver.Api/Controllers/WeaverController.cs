using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Weaver.Api.Controllers
{
    [ApiController]
    [Route("api/v1/weaver")]
    public class WeaverController : ControllerBase
    {
        private readonly IContextSynthesizer _synthesizer;
        private readonly ISummarizer _weaverSummarizer;
        private readonly ISessionSummarizer _sessionSummarizer;
        private readonly ILibrarianClient _librarianClient;
        private readonly ILogger<WeaverController> _logger;

        public WeaverController(
            IContextSynthesizer synthesizer,
            ISummarizer weaverSummarizer,
            ISessionSummarizer sessionSummarizer,
            ILibrarianClient librarianClient,
            ILogger<WeaverController> logger)
        {
            _synthesizer = synthesizer ?? throw new ArgumentNullException(nameof(synthesizer));
            _weaverSummarizer = weaverSummarizer ?? throw new ArgumentNullException(nameof(weaverSummarizer));
            _sessionSummarizer = sessionSummarizer ?? throw new ArgumentNullException(nameof(sessionSummarizer));
            _librarianClient = librarianClient ?? throw new ArgumentNullException(nameof(librarianClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        // POST /api/v1/weaver/synthesize
        // Accepts a SynthRequest: either RetrievedChunks is provided OR CollectionNames+UserQuery are provided.
        // Returns SynthResponse containing a single synthesized context string ready to inject into chat.
        [HttpPost("synthesize")]
        public async Task<IActionResult> SynthesizeContext([FromBody] SynthRequest request, CancellationToken ct = default)
        {
            if (request == null) return BadRequest("Missing request body.");

            List<string> chunks = new();
            try
            {
                // If caller provided retrieved chunks, use them; otherwise ask Librarian to retrieve.
                if (request.RetrievedChunks != null && request.RetrievedChunks.Any())
                {
                    chunks = request.RetrievedChunks!;
                }
                else
                {
                    // Build a RetrieveRequest using provided collection names and query.
                    var rr = new RetrieveRequest
                    {
                        Query = request.UserQuery ?? string.Empty,
                        CollectionNames = request.CollectionNames ?? new List<string>(),
                        TopK = 5
                    };

                    var retrieveResp = await _librarianClient.RetrieveAsync(rr, ct).ConfigureAwait(false);
                    if (retrieveResp?.Contexts != null && retrieveResp.Contexts.Any())
                    {
                        chunks = retrieveResp.Contexts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
                    }
                }

                // If nothing retrieved but attachments provided, synthesizer can still incorporate attachments.
                // TODO: Careful with VL models, might need to disable attachment injection for them.
                var attachmentDescriptions = request.AttachmentDescriptions ?? new List<string>();

                if (!chunks.Any() && (attachmentDescriptions == null || !attachmentDescriptions.Any()))
                {
                    // Nothing meaningful to synthesize
                    return Ok(new SynthResponse { SynthesizedContext = string.Empty, TokenEstimate = 0, Truncated = false });
                }

                // Use the ContextSynthesizer to create a single context block.
                // Pass an empty conversation/messages list and sessionId (if provided) as required by your synthesizer API.
                var sessionId = Guid.TryParse(request.SessionId ?? string.Empty, out var sid) ? sid : Guid.Empty;

                // If requester provided RecentMessages (simple text lines) convert them into ServerMessage objects
                var currentConversation = new List<ServerMessage>();
                if (request.RecentMessages != null && request.RecentMessages.Any())
                {
                    foreach (var text in request.RecentMessages)
                    {
                        currentConversation.Add(new ServerMessage
                        {
                            SemanticRole =
                                "user", // We treat recent messages as neutral textual content for dedupe/filtering
                            Contents = new List<ServerMessageContentPart>
                                { new() { Text = text } },
                            CreatedUtc = DateTime.UtcNow
                        });
                    }
                }

                var synthesized = await _synthesizer.ProcessAndInjectContextAsync(
                    rawContextChunks: chunks,
                    attachmentDescriptions: attachmentDescriptions,
                    userQuery: request.UserQuery ?? string.Empty,
                    currentConversation: currentConversation,
                    sessionId: sessionId,
                    linkedCollectionNames: request.CollectionNames ?? new List<string>(),
                    modelSettings: request.ModelSettings,
                    ct).ConfigureAwait(false);

                // Optionally try to estimate tokens (simple heuristic)
                int? tokenEstimate = synthesized?.Length > 0 ? Math.Max(1, synthesized.Length / 4) : 0;
                var truncated = false; // synthesizer may already handle truncation; we don't enforce further here.

                return Ok(new SynthResponse { SynthesizedContext = synthesized ?? string.Empty, TokenEstimate = tokenEstimate, Truncated = truncated });
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("SynthesizeContext cancelled.");
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WeaverController.SynthesizeContext failed.");
                return StatusCode(500, "Synthesis failed.");
            }
        }

        // TODO: Migrate Weaver to direct EF Core connection to ApplicationDbContext to avoid network transfer of chat logs. Change the Server to call the LOCAL weaver endpoint.
        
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
    }
}