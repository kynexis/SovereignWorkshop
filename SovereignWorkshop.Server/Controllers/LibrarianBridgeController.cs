using System.Net.Http;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/librarian")]
public class 
    LibrarianBridgeController : ControllerBase
{
    private readonly ILogger<LibrarianBridgeController> _logger;
    private readonly ILibrarianClient? _librarian;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _cfg;
    private readonly ApplicationDbContext _db;

    public LibrarianBridgeController(ILogger<LibrarianBridgeController> logger,
        IHttpClientFactory httpFactory, IConfiguration cfg, ApplicationDbContext db, ILibrarianClient? librarian = null)
    {
        _logger = logger;
        _librarian = librarian;
        _httpFactory = httpFactory;
        _cfg = cfg;
        _db = db;
    }

    // GET /api/librarian/collections
    // Proxies to the Librarian service and returns its collection list to the client.
    [HttpGet("collections")]
    public async Task<IActionResult> ListCollections(CancellationToken ct)
    {
        if (_librarian == null) return StatusCode(503, "RAG is disabled.");
        try
        {
            var cols = await _librarian.ListCollectionsAsync(ct).ConfigureAwait(false);
            return Ok(cols);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to list collections via ILibrarianClient.");
            return StatusCode(500, new { error = ex.Message });
        }
    }

    // DTO for link request
    public class LinkCollectionByIdDto
    {
        public Guid CollectionId { get; set; }
        public string? CachedCollectionName { get; set; }
    }

    // DTOs for multi-collection linking
    public record CollectionLinkDto(Guid CollectionId, bool IsWarm, string? CachedCollectionName);
    public record LinkCollectionsRequest(List<CollectionLinkDto> Collections);
    public record UpdateIsWarmStatusRequest(bool IsWarm);

    // GET /api/librarian/sessions/{sessionId}/collections
    // Returns all linked collections for a given session.
    [HttpGet("sessions/{sessionId:guid}/collections")]
    public async Task<IActionResult> GetLinkedCollections([FromRoute] Guid sessionId, CancellationToken ct)
    {
        var session = await _db.Sessions.Include(s => s.CollectionLinks).FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session == null) return NotFound($"Session {sessionId} not found");

        var linkedCollections = session.CollectionLinks.Select(link => new
        {
            link.CollectionId,
            link.CollectionName,
            link.IsWarm,
        }).ToList();

        return Ok(linkedCollections);
    }

    // POST /api/librarian/sessions/{sessionId}/collections
    // Links multiple collections to a session, creating or updating SessionCollectionLink entities.
    [HttpPost("sessions/{sessionId:guid}/collections")]
    public async Task<IActionResult> LinkMultipleCollections([FromRoute] Guid sessionId, [FromBody] LinkCollectionsRequest request, CancellationToken ct)
    {
        if (_librarian == null) return StatusCode(503, "RAG is disabled.");
        if (request?.Collections == null || !request.Collections.Any())
        {
            return BadRequest("Request body must contain a list of collections to link.");
        }

        var session = await _db.Sessions.Include(s => s.CollectionLinks).FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session == null) return NotFound($"Session {sessionId} not found");

        var responseMessages = new List<string>();

        foreach (var incomingLink in request.Collections)
        {
            var existingLink = session.CollectionLinks.FirstOrDefault(l => l.CollectionId == incomingLink.CollectionId);

            // Strict validation: ensure the supplied collectionId exists in Librarian.
            var collections = await _librarian.ListCollectionsAsync(ct).ConfigureAwait(false);
            var match = collections.FirstOrDefault(c => c.Id == incomingLink.CollectionId);
            if (match == null)
            {
                responseMessages.Add($"CollectionId {incomingLink.CollectionId} not found in Librarian service; skipping.");
                continue;
            }

          if (existingLink != null)
                {
                    existingLink.IsWarm = incomingLink.IsWarm;
                    existingLink.CollectionName = match.Name;
                    _db.SessionCollectionLinks.Update(existingLink);
                    responseMessages.Add($"Updated link for collection {match.Name} ({incomingLink.CollectionId}).");
                }
                else
                {
                    var newLink = new Data.Entities.SessionCollectionLink
                    {
                        SessionId = sessionId,
                        CollectionId = incomingLink.CollectionId,
                        CollectionName = match.Name,
                        IsWarm = incomingLink.IsWarm
                    };
                    session.CollectionLinks.Add(newLink);
                    responseMessages.Add($"Created link for collection {match.Name} ({incomingLink.CollectionId}).");
                }
        }

        await _db.SaveChangesAsync(ct);

        return Ok(new { message = "Collections linking processed.", details = responseMessages });
    }

    // PUT /api/librarian/sessions/{sessionId}/collections/{collectionId}/iswarm
    // Updates the IsWarm status for a specific linked collection.
    [HttpPut("sessions/{sessionId:guid}/collections/{collectionId:guid}/iswarm")]
    public async Task<IActionResult> UpdateIsWarmStatus([FromRoute] Guid sessionId, [FromRoute] Guid collectionId, [FromBody] UpdateIsWarmStatusRequest request, CancellationToken ct)
    {
        if (request == null) return BadRequest("Request body is required.");

        var link = await _db.SessionCollectionLinks.FindAsync(sessionId, collectionId);
        if (link == null) return NotFound($"Link for Session {sessionId} and Collection {collectionId} not found.");

        link.IsWarm = request.IsWarm;
        _db.SessionCollectionLinks.Update(link);
        await _db.SaveChangesAsync(ct);

        return Ok(new { message = $"Updated IsWarm status for collection {collectionId} to {request.IsWarm}.", link.IsWarm });
    }

    // DELETE /api/librarian/sessions/{sessionId}/collections/{collectionId}
    // Unlinks a collection from a session.
    [HttpDelete("sessions/{sessionId:guid}/collections/{collectionId:guid}")]
    public async Task<IActionResult> UnlinkCollection([FromRoute] Guid sessionId, [FromRoute] Guid collectionId, CancellationToken ct)
    {
        var link = await _db.SessionCollectionLinks.FindAsync(sessionId, collectionId);
        if (link == null) return NotFound($"Link for Session {sessionId} and Collection {collectionId} not found.");

        _db.SessionCollectionLinks.Remove(link);
        await _db.SaveChangesAsync(ct);

        return Ok(new { message = $"Collection {collectionId} unlinked from session {sessionId}." });
    }



    [HttpPost("intake/session-summary")]
    public async Task<IActionResult> IntakeSessionSummary([FromBody] SessionSummaryIntakeRequest request, CancellationToken ct)
    {
        if (_librarian == null) return StatusCode(503, "RAG is disabled.");
        try
        {
            var response = await _librarian.IntakeSessionSummaryAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<object>(cancellationToken: ct);
                return Accepted(body);
            }
            return StatusCode((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to proxy session summary intake to Librarian.");
            return StatusCode(500, new { error = ex.Message });
        }
    }


      // PUT /api/librarian/sessions/{sessionId}/collection
    // Links the given session to a Librarian collection by id (creates SessionCollectionLink row).
    [HttpPut("sessions/{sessionId:guid}/collection")]
    public async Task<IActionResult> LinkSessionToCollection([FromRoute] Guid sessionId,
        [FromBody] LinkCollectionByIdDto dto, CancellationToken ct)
    {
        if (_librarian == null) return StatusCode(503, "RAG is disabled.");
        if (dto == null) return BadRequest("request body required");

        var collections = await _librarian.ListCollectionsAsync(ct).ConfigureAwait(false);
        var match = collections.FirstOrDefault(c => c.Id == dto.CollectionId);
        if (match == null)
        {
            return BadRequest(new { error = "CollectionId not found in Librarian service." });
        }

        var session = await _db.Sessions.Include(s => s.CollectionLinks).FirstOrDefaultAsync(s => s.Id == sessionId, ct).ConfigureAwait(false);
        if (session == null) return NotFound($"Session {sessionId} not found");

        var collectionName = string.IsNullOrWhiteSpace(dto.CachedCollectionName) ? match.Name : dto.CachedCollectionName;

        var existingLink = session.CollectionLinks.FirstOrDefault(l => l.CollectionId == dto.CollectionId);
        if (existingLink != null)
        {
            existingLink.CollectionName = collectionName;
            existingLink.IsWarm = true;
            _db.SessionCollectionLinks.Update(existingLink);
        }
        else
        {
            var newLink = new Data.Entities.SessionCollectionLink
            {
                SessionId = sessionId,
                CollectionId = dto.CollectionId,
                CollectionName = collectionName,
                IsWarm = true
            };
            session.CollectionLinks.Add(newLink);
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return Ok(new
        {
            message = $"Linked session {sessionId} to collection {collectionName}",
            collectionId = dto.CollectionId,
            collectionName = collectionName
        });
    }

    // POST /api/librarian/admin/seed
    // Proxies multipart/form upload to Librarian's /api/v1/admin/seed endpoint.
    [HttpPost("admin/seed")]
    [DisableRequestSizeLimit] // optional — adjust as needed
    public async Task<IActionResult> ProxySeedUpload(CancellationToken ct)
    {
        // Ensure a base url is configured
        var baseUrl = _cfg["Librarian:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
            return StatusCode(500, new { error = "Librarian base URL not configured (Librarian:BaseUrl)" });

        // Ensure request is multipart
        if (!Request.HasFormContentType)
            return BadRequest(new { error = "Expected multipart/form-data" });

        try
        {
            var client = _httpFactory.CreateClient();
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");

            // Forward the incoming request's form data and files to the Librarian service
            var targetUrl = "api/v1/admin/seed";

            // Build multipart content
            var form = await Request.ReadFormAsync(ct).ConfigureAwait(false);
            using var content = new MultipartFormDataContent();

            // Copy non-file fields (form fields that are not file uploads)
            foreach (var kvp in form.Where(f => f.Value.Count > 0 && Request.Form.Files.All(ff => ff.Name != f.Key)))
            {
                foreach (var v in kvp.Value)
                {
                    content.Add(new StringContent(v ?? string.Empty), kvp.Key);
                }
            }

            // Copy files
            foreach (var file in form.Files)
            {
                if (file.Length <= 0) continue;
                var streamContent = new StreamContent(file.OpenReadStream());
                // copy content type if present
                if (!string.IsNullOrEmpty(file.ContentType))
                    streamContent.Headers.ContentType =
                        new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);

                // NOTE: using the file's field name and filename as provided
                content.Add(streamContent, file.Name, file.FileName);
            }

            // Forward request
            var resp = await client.PostAsync(targetUrl, content, ct).ConfigureAwait(false);

            // Relay status and body as plain JSON string (avoid ambiguous JsonDocument overloads).
            var respBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(respBody))
            {
                return StatusCode((int)resp.StatusCode);
            }

            return Content(respBody, "application/json", System.Text.Encoding.UTF8);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499, new { error = "Client canceled" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to proxy admin/seed to Librarian");
            return StatusCode(500, new { error = ex.Message });
        }
    }
}