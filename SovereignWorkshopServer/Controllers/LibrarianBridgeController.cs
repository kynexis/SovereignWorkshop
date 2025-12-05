using System.Net.Http;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/librarian")]
public class LibrarianBridgeController : ControllerBase
{
    private readonly ILogger<LibrarianBridgeController> _logger;
    private readonly ILibrarianClient _librarian;
    private readonly IConfiguration _cfg;
    private readonly ApplicationDbContext _db;

    public LibrarianBridgeController(ILogger<LibrarianBridgeController> logger,
        ILibrarianClient librarian, IConfiguration cfg, ApplicationDbContext db)
    {
        _logger = logger;
        _librarian = librarian;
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
}
