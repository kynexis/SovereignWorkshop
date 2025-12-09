using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Illuminator;
using MimeTypeCore;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;

namespace SovereignWorkshop.Server.Services;

public class AttachmentProcessor : IAttachmentProcessor
{
    private readonly IAttachmentStore _attachmentStore; // This is for local storage - will likely be removed or refactored later
    private readonly ILogger<AttachmentProcessor> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IIlluminatorClient _illuminatorClient;

    public AttachmentProcessor(IAttachmentStore attachmentStore, ILogger<AttachmentProcessor> logger, ApplicationDbContext db, IIlluminatorClient illuminatorClient)
    {
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _illuminatorClient = illuminatorClient ?? throw new ArgumentNullException(nameof(illuminatorClient));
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
                    // Extract base64 data and media type
                    var dataUriParts = contentPart.DataUri.Split(',', 2);
                    if (dataUriParts.Length != 2)
                    {
                        _logger.LogWarning("Invalid DataUri format for session {SessionId}. Skipping attachment.", sessionId);
                        continue;
                    }
                    var base64Data = dataUriParts[1];
                    var mediaType = contentPart.MediaType ?? "application/octet-stream";

                    byte[] fileBytes = Convert.FromBase64String(base64Data);
                    await using var memoryStream = new MemoryStream(fileBytes);

                    // Filename fallback if not provided
                    var filename = !string.IsNullOrWhiteSpace(contentPart.Text) ? contentPart.Text : Guid.NewGuid().ToString();
                    // Add appropriate file extension based on media type
                    filename = Path.ChangeExtension(filename, GetFileExtensionFromMediaType(mediaType));

                    var fileReference = await _illuminatorClient.UploadFileAndDescribeAsync(memoryStream, filename);

                    if (fileReference != null)
                    {
                        // Persist AttachmentEntity into DB (single source of truth)
                        // Note: The Illuminator service is now responsible for saving the file,
                        // we only record the reference and description.
                        var entity = new AttachmentEntity
                        {
                            Id = Guid.NewGuid().ToString("N"), // Generate a new ID for consistency, or use fileReference.Id if Illuminator returns it
                            FileName = fileReference.FileName,
                            ContentType = mediaType,
                            RelativePath = fileReference.FileUrl, // Store the URL from Illuminator
                            Size = fileBytes.Length, // Use original size from base64
                            UploadedUtc = DateTime.UtcNow,
                            Description = fileReference.Description, // Store the description
                            SessionId = sessionId
                        };
                        _db.Attachments.Add(entity);
                        _logger.LogInformation("Attempting to save attachment {AttachmentId} to the database.", entity.Id);
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                        _logger.LogInformation("Successfully saved attachment {AttachmentId} to the database.", entity.Id);

                        processedContents.Add(new ServerMessageContentPart
                        {
                            AttachmentId = entity.Id, // Use the AttachmentEntity's ID
                            MediaType = contentPart.MediaType,
                            Text = contentPart.Text, // Keep original text if any
                            DataUri = null // DataUri is no longer passed to the LLM context
                        });
                    }
                    else
                    {
                        _logger.LogWarning("Illuminator service returned null file reference for session {SessionId}. Attaching as raw text.", sessionId);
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
                    _logger.LogError(ex, "Failed to process attachment via Illuminator service for session {SessionId}. Attaching as raw text.", sessionId);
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
                // No inline data -> keep as-is (this might be a text-only part or an already processed attachment)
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

    private static string GetFileExtensionFromMediaType(string mediaType)
    {
        return mediaType.ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/webp" => ".webp",
            "application/pdf" => ".pdf",
            "text/plain" => ".txt",
            "text/html" => ".html",
            "application/json" => ".json",
            _ => ".bin" // Default binary extension
        };
    }
}