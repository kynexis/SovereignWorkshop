using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Storage;

namespace SovereignWorkshop.Server.Repositories;

public class EfSessionRepository : ISessionRepository
{
    private readonly ApplicationDbContext _db;
    private readonly IAttachmentStore _attachmentStore;
    private readonly IWebHostEnvironment _webHostEnvironment;
    private readonly ILogger<EfSessionRepository> _logger;

    public EfSessionRepository(ApplicationDbContext db, IAttachmentStore attachmentStore, IWebHostEnvironment webHostEnvironment, ILogger<EfSessionRepository> logger)
    {
        _db = db;
        _attachmentStore = attachmentStore;
        _webHostEnvironment = webHostEnvironment;
        _logger = logger;
    }

    public async Task<SessionEntityDto> CreateAsync(SessionInternalDto dto)
    {
        var entity = new SessionEntity
        {
            Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
            Name = dto.Name,
            // Ensure CreatedUtc is explicit UTC (defensive: normalize dto.CreatedUtc if provided)
            CreatedUtc = DateTime.SpecifyKind(
                (dto.CreatedUtc == default ? DateTime.UtcNow : dto.CreatedUtc),
                DateTimeKind.Utc),
            UpdatedUtc = dto.UpdatedUtc,
            CurrentGhostIdentity = dto.CurrentGhostIdentity,
            Temperature = dto.Temperature,
            TopP = dto.TopP,
            SystemInstructions = dto.SystemInstructions,
            CustomInstructions = dto.CustomInstructions
        };

        _db.Sessions.Add(entity);
        await _db.SaveChangesAsync();
        return new SessionEntityDto(entity.Id, entity.Name, entity.CreatedUtc, entity.UpdatedUtc, dto);
    }

    public async Task<SessionEntityDto?> GetByIdAsync(Guid id)
    {
        var e = await _db.Sessions
            .Include(s => s.Attachments) // Include attachments
            .Include(s => s.CollectionLinks) // load linked collections
            .FirstOrDefaultAsync(s => s.Id == id);

        if (e == null) return null;

        // Load messages from the new Messages / MessageParts tables (authoritative).
        var messages = new List<ServerMessage>();

        var rows = await _db.Messages
            .Where(m => m.SessionId == id && !m.IsArchived && !m.IsCompacted)
            // Order by CreatedUtc then by Id to produce deterministic ordering when timestamps are equal
            .OrderBy(m => m.CreatedUtc)
            .ThenBy(m => m.Id)
            .Select(m => new
            {
                m.Id,
                m.SemanticRole,
                m.GhostIdentity,
                m.IsTransient,
                m.DoNotSummarize,
                m.IsForModel,
                m.ClientMessageId,
                m.CreatedUtc,
                Parts = m.Parts.OrderBy(p => p.Ordinal).Select(p => new { p.Text, p.ThinkingText, p.DataUri, p.MediaType, p.AttachmentId }).ToList()
            }).ToListAsync();

        // Debug: log the first few rows' CreatedUtc/Id for diagnosis (inspectable and deterministic).
        try
        {
            var preview = rows.Take(8).Select(r => new { r.Id, r.CreatedUtc, r.SemanticRole }).ToList();
            _logger.LogDebug(
                "EfSessionRepository.GetByIdAsync: first {Count} message rows for session {SessionId}: {@Preview}",
                preview.Count, id, preview);
        }
        catch
        {
            // swallow any logging errors - diagnostics only
        }

        foreach (var r in rows)
        {
            var parts = r.Parts.Select(p => new ServerMessageContentPart(p.Text, p.DataUri, p.MediaType, p.ThinkingText)
            {
                AttachmentId = p.AttachmentId
            }).ToList();
            messages.Add(new ServerMessage
            {
                Id = r.Id,
                SessionId = id,
                SemanticRole = r.SemanticRole,
                Contents = parts,
                GhostIdentity = r.GhostIdentity,
                IsTransient = r.IsTransient,
                DoNotSummarize = r.DoNotSummarize,
                IsForModel = r.IsForModel,
                ClientMessageId = r.ClientMessageId,
                // Ensure CreatedUtc is treated as UTC (DB datetime has no Kind information)
                CreatedUtc = DateTime.SpecifyKind(r.CreatedUtc, DateTimeKind.Utc)
            });
        }

        // Map attachments to AttachmentMetadata
        var attachments = e.Attachments.Select(a => new AttachmentMetadata(
            a.Id, a.FileName, a.ContentType ?? "application/octet-stream", a.RelativePath, a.Size, a.SessionId
        )).ToList();

        // Map collection links
        var links = e.CollectionLinks.Select(l => new SessionCollectionLinkDto(l.CollectionId, l.CollectionName, l.IsWarm)).ToList();

        var sessionData = new SessionInternalDto
        {
            Id = e.Id,
            Messages = messages,
            CurrentGhostIdentity = e.CurrentGhostIdentity,
            Temperature = e.Temperature,
            TopP = e.TopP,
            Attachments = attachments,
            SystemInstructions = e.SystemInstructions,
            CustomInstructions = e.CustomInstructions,
            CollectionLinks = links,
        };
        return new SessionEntityDto(e.Id, e.Name, e.CreatedUtc, e.UpdatedUtc, sessionData);
    }

    public async Task<IEnumerable<SessionEntityDto>> ListAsync(int skip = 0, int take = 100)
    {
        var q = await _db.Sessions.OrderByDescending(s => s.CreatedUtc).Skip(skip).Take(take).ToListAsync();
        return q.Select(e =>
        {
            var sessionData = new SessionInternalDto
            {
                Messages = new List<ServerMessage>(), // Messages are not loaded in ListAsync
                CurrentGhostIdentity = e.CurrentGhostIdentity,
                Temperature = e.Temperature,
                TopP = e.TopP,
                SystemInstructions = e.SystemInstructions,
                CustomInstructions = e.CustomInstructions
            };
            return new SessionEntityDto(e.Id, e.Name, e.CreatedUtc, e.UpdatedUtc, sessionData);
        });
    }

    public async Task<bool> UpdateSystemInstructionsAsync(Guid id, string? newSystemInstructions)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return false;
        e.SystemInstructions = string.IsNullOrWhiteSpace(newSystemInstructions) ? null : newSystemInstructions;
        e.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> UpdateAgentRoleAsync(Guid id, string agentRole, string? customInstructions, string? newSystemInstructions)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return false;
        e.CurrentGhostIdentity = agentRole;
        e.CustomInstructions = string.IsNullOrWhiteSpace(customInstructions) ? null : customInstructions;
        e.SystemInstructions = string.IsNullOrWhiteSpace(newSystemInstructions) ? null : newSystemInstructions;
        e.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> UpdateCustomInstructionsAsync(Guid id, string? customInstructions, string? composedPrompt)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return false;
        e.CustomInstructions = string.IsNullOrWhiteSpace(customInstructions) ? null : customInstructions;
        e.SystemInstructions = string.IsNullOrWhiteSpace(composedPrompt) ? null : composedPrompt;
        e.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var session = await _db.Sessions.FindAsync(id);

        if (session == null) return false;

        // Remove the session from the database.
        _db.Sessions.Remove(session);
        await _db.SaveChangesAsync();

        // Now, delete the physical directory for the session's attachments.
        var sessionAttachmentPath = Path.Combine(_webHostEnvironment.ContentRootPath, "Attachments", id.ToString());
        if (Directory.Exists(sessionAttachmentPath))
        {
            try
            {
                Directory.Delete(sessionAttachmentPath, recursive: true);
            }
            catch (Exception ex)
            {
                // Log the error but don't fail the whole operation,
                // as the database portion was successful.
                _logger.LogError(ex, "Failed to delete attachment directory for session {SessionId}", id);
            }
        }

        return true;
    }

    public async Task<bool> UpdateAsync(Guid id, string newName, string? newCurrentGhostIdentity)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return false;
        e.UpdatedUtc = DateTime.UtcNow;
        e.Name = newName;
        e.CurrentGhostIdentity = newCurrentGhostIdentity;
        await _db.SaveChangesAsync();
        return true;
    }

    // Efficient append: deserialize existing messages, append the single message, reserialize.
    // This is cheaper in practice than building the whole SessionInternalDto on the controller side.
    public async Task<bool> AppendMessageAsync(Guid sessionId, ServerMessage serverMessage)
    {
        // Ensure session exists
        var session = await _db.Sessions.FindAsync(sessionId);
        if (session == null) return false;

        // Log incoming message details to help diagnose persistence issues (e.g. system messages).
        // We intentionally persist ALL messages regardless of semantic role or IsTransient.
        _logger.LogDebug(
            "Appending message to session {SessionId}: MessageId={MessageId}, Role={Role}, IsTransient={IsTransient}",
            sessionId, serverMessage.Id, serverMessage.SemanticRole, serverMessage.IsTransient);

        // Idempotency check:
        // If the caller provided a non-empty message Id and it already exists in the DB,
        // assume this message was already persisted and skip re-inserting it.
        if (serverMessage.Id != Guid.Empty)
        {
            var exists = await _db.Messages.AnyAsync(m => m.Id == serverMessage.Id);
            if (exists)
            {
                _logger.LogDebug(
                    "AppendMessageAsync: message {MessageId} already exists for session {SessionId}, skipping insert.",
                    serverMessage.Id, sessionId);
                // Still update session UpdatedUtc for convenience
                session.UpdatedUtc = DateTime.UtcNow;
                await _db.SaveChangesAsync();
                return true;
            }
        }

        // Create MessageEntity (append-only)
        var msgEntity = new MessageEntity
        {
            Id = serverMessage.Id == Guid.Empty ? Guid.NewGuid() : serverMessage.Id,
            SessionId = sessionId,
            SemanticRole = serverMessage.SemanticRole,
            GhostIdentity = serverMessage.GhostIdentity,
            IsTransient = serverMessage.IsTransient,
            DoNotSummarize = serverMessage.DoNotSummarize,
            IsForModel = serverMessage.IsForModel,
            IsArchived = serverMessage.IsArchived,
            IsCompacted = serverMessage.IsCompacted,
            ClientMessageId = serverMessage.ClientMessageId,
            // Ensure CreatedUtc is explicit UTC (defensive: normalize dto.CreatedUtc if provided)
            CreatedUtc = DateTime.SpecifyKind(
                (serverMessage.CreatedUtc == default ? DateTime.UtcNow : serverMessage.CreatedUtc),
                DateTimeKind.Utc),
        };

        // Add part rows if present
        if (serverMessage.Contents != null && serverMessage.Contents.Count > 0)
        {
            for (int i = 0; i < serverMessage.Contents.Count; i++)
            {
                var p = serverMessage.Contents[i];
                var part = new MessagePartEntity
                {
                    Id = Guid.NewGuid(),
                    MessageId = msgEntity.Id,
                    Text = p.Text,
                    ThinkingText = p.ThinkingText,
                    DataUri = p.DataUri,
                    MediaType = p.MediaType,
                    Ordinal = i
                };
                msgEntity.Parts.Add(part);
                _db.MessageParts.Add(part);
            }
        }
        _db.Messages.Add(msgEntity);

        // Optionally update Sessions.UpdatedUtc for convenience (do not rewrite MessagesJson here).
        session.UpdatedUtc = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "EfSessionRepository.AppendMessageAsync: SaveChangesAsync failed for session {SessionId}, message {MessageId}",
                sessionId, msgEntity.Id);
            // Surface to diagnostics buffer as well
            try
            {
                _logger.LogDebug("Reporting error to queue buffer (if available)");
            }
            catch
            {
                // ignore
            }

            throw;
        }

        return true;
    }

    public async Task<int> ArchiveMessagesAsync(Guid sessionId, IEnumerable<Guid> messageIds)
    {
        var ids = new HashSet<Guid>(messageIds);
        if (ids.Count == 0) return 0;

        var messages = await _db.Messages
            .Where(m => m.SessionId == sessionId && ids.Contains(m.Id) && !m.IsArchived)
            .ToListAsync();

        foreach (var msg in messages)
        {
            msg.IsArchived = true;
            msg.UpdatedUtc = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();
        return messages.Count;
    }

    public async Task<int> CompactMessagesAsync(Guid sessionId, IEnumerable<Guid> messageIds)
    {
        var ids = new HashSet<Guid>(messageIds);
        if (ids.Count == 0) return 0;

        var messages = await _db.Messages
            .Where(m => m.SessionId == sessionId && ids.Contains(m.Id) && !m.IsCompacted)
            .ToListAsync();

        foreach (var msg in messages)
        {
            msg.IsCompacted = true;
            msg.UpdatedUtc = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();
        return messages.Count;
    }

    public async Task<bool> UpdateMessageTextAsync(Guid sessionId, Guid messageId, string newText)
    {
        var msg = await _db.Messages
            .FirstOrDefaultAsync(m => m.Id == messageId && m.SessionId == sessionId);

        if (msg == null) return false;

        var firstPart = await _db.MessageParts
            .OrderBy(p => p.Ordinal)
            .FirstOrDefaultAsync(p => p.MessageId == messageId);

        if (firstPart != null)
        {
            firstPart.Text = newText;
        }
        else
        {
            firstPart = new MessagePartEntity
            {
                Id = Guid.NewGuid(),
                MessageId = messageId,
                Text = newText,
                Ordinal = 0
            };
            _db.MessageParts.Add(firstPart);
        }

        msg.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }
}