using System.Net.Http;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/librarian")]
public class LibrarianBridgeController : ControllerBase
{
    private readonly ILogger<LibrarianBridgeController> _logger;
    private readonly ILibrarianClient _librarian;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _cfg;
    private readonly ApplicationDbContext _db;

    public LibrarianBridgeController(ILogger<LibrarianBridgeController> logger,
        ILibrarianClient librarian, IHttpClientFactory httpFactory, IConfiguration cfg, ApplicationDbContext db)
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
        // Use ILibrarianClient to list collections and return them directly.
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

    // PUT /api/librarian/sessions/{sessionId}/collection
    // Links the given session to a Librarian collection by id (stores CollectionId and optional cached name).
    [HttpPut("sessions/{sessionId:guid}/collection")]
    public async Task<IActionResult> LinkSessionToCollection([FromRoute] Guid sessionId,
        [FromBody] LinkCollectionByIdDto dto, CancellationToken ct)
    {
        if (dto == null) return BadRequest("request body required");

        // Strict validation: ensure the supplied collectionId exists in Librarian.
        var collections = await _librarian.ListCollectionsAsync(ct).ConfigureAwait(false);
        var match = collections.FirstOrDefault(c => c.Id == dto.CollectionId);
        if (match == null)
        {
            return BadRequest(new { error = "CollectionId not found in Librarian service." });
        }

        var session = await _db.Sessions.FindAsync(new object[] { sessionId }, ct).ConfigureAwait(false);
        if (session == null) return NotFound($"Session {sessionId} not found");

        // Store the logical reference (no cross-db FK). Also store a cached display name for UI convenience.
        session.GetType().GetProperty("CollectionId")?.SetValue(session, dto.CollectionId);
        session.GetType().GetProperty("CachedCollectionName")?.SetValue(session,
            string.IsNullOrWhiteSpace(dto.CachedCollectionName) ? match.Name : dto.CachedCollectionName);

        _db.Sessions.Update(session);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return Ok(new
        {
            message = $"Linked session {sessionId} to collection {dto.CollectionId}", collectionId = dto.CollectionId,
            cachedName = session.GetType().GetProperty("CachedCollectionName")?.GetValue(session)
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
                    content.Add(new StringContent(v), kvp.Key);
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