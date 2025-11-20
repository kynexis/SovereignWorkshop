using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Requests;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Services;

public class AttachmentProcessor : IAttachmentProcessor
{
    private readonly IAttachmentStore _attachmentStore;
    private readonly ILogger<AttachmentProcessor> _logger;
    private readonly ApplicationDbContext _db;

    public AttachmentProcessor(IAttachmentStore attachmentStore, ILogger<AttachmentProcessor> logger, ApplicationDbContext db)
    {
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<List<ServerMessageContentPart>> ProcessAsync(
        ClientRequestDto req,
        Guid sessionId,
        CancellationToken ct = default)
    {
        var processedContents = new List<ServerMessageContentPart>();

        if (req?.contents == null) return processedContents;

        foreach (var contentPart in req.contents)

        {
            if (!string.IsNullOrWhiteSpace(contentPart.DataUri) &&
                contentPart.DataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    // Filename fallback if not provided
                    var filename = !string.IsNullOrWhiteSpace(contentPart.Text) ? contentPart.Text : Guid.NewGuid().ToString();

                    var attachmentMetadata = await _attachmentStore.SaveAttachmentAsync(
                        contentPart.DataUri,
                        filename,
                        contentPart.MediaType ?? "application/octet-stream",
                        sessionId);

                    if (attachmentMetadata != null)
                    {
                        // Persist AttachmentEntity into DB (single source of truth)
                        var existingAttachment = await _db.Attachments.FindAsync(attachmentMetadata.Id);
                        if (existingAttachment == null)
                        {
                            var entity = new AttachmentEntity
                            {
                                Id = attachmentMetadata.Id,
                                FileName = attachmentMetadata.FileName,
                                ContentType = attachmentMetadata.ContentType,
                                RelativePath = attachmentMetadata.RelativePath,
                                Size = attachmentMetadata.Size,
                                UploadedUtc = DateTime.UtcNow,
                                SessionId = sessionId
                            };
                            _db.Attachments.Add(entity);
                            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                        }

                        processedContents.Add(new ServerMessageContentPart
                        {
                            AttachmentId = attachmentMetadata.Id,
                            MediaType = contentPart.MediaType,
                            Text = contentPart.Text,
                            DataUri = null
                        });
                    }
                    else
                    {
                        _logger.LogWarning("AttachmentStore returned null metadata for a saved attachment (session {SessionId}).", sessionId);
                        processedContents.Add(new ServerMessageContentPart
                        {
                            Text = contentPart.Text,
                            DataUri = contentPart.DataUri,
                            MediaType = contentPart.MediaType
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to save inline attachment for session {SessionId}. Including as text.", sessionId);
                    processedContents.Add(new ServerMessageContentPart
                    {
                        Text = contentPart.Text,
                        DataUri = contentPart.DataUri,
                        MediaType = contentPart.MediaType
                    });
                }
            }
            else
            {
                // No inline data -> keep as-is
                processedContents.Add(new ServerMessageContentPart
                {
                    Text = contentPart.Text,
                    DataUri = contentPart.DataUri,
                    MediaType = contentPart.MediaType,
                    AttachmentId = contentPart.AttachmentId
                });
            }
        }

        return processedContents;
    }
}