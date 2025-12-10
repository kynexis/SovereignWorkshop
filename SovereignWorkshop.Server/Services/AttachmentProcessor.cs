using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;

namespace SovereignWorkshop.Server.Services;

public class AttachmentProcessor : IAttachmentProcessor
{
    private readonly IAttachmentStore _attachmentStore;
    private readonly ILogger<AttachmentProcessor> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IIlluminatorClient _illuminatorClient;
    private readonly AttachmentsOptions _attachmentOptions;
    private readonly IConfiguration _configuration;

    public AttachmentProcessor(IAttachmentStore attachmentStore, ILogger<AttachmentProcessor> logger, ApplicationDbContext db, IIlluminatorClient illuminatorClient, IOptions<AttachmentsOptions> attachmentOptions, IConfiguration configuration)
    {
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _illuminatorClient = illuminatorClient ?? throw new ArgumentNullException(nameof(illuminatorClient));
        _attachmentOptions = attachmentOptions.Value ?? throw new ArgumentNullException(nameof(attachmentOptions));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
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
                    var base64Data = contentPart.DataUri; // SaveAttachmentAsync expects full DataUri
                    var mediaType = contentPart.MediaType ?? "application/octet-stream";
                    var filename = !string.IsNullOrWhiteSpace(contentPart.Text) ? contentPart.Text : Guid.NewGuid().ToString();
                    filename = Path.ChangeExtension(filename, GetFileExtensionFromMediaType(mediaType));

                    // 1. Save attachment to file system and DB
                    var metadata = await _attachmentStore.SaveAttachmentAsync(base64Data, filename, mediaType, sessionId);
                    
                    // 2. Construct public URL
                    string? publicBaseUrl = _configuration["Illuminator:BaseUrl"];
                    if (string.IsNullOrWhiteSpace(publicBaseUrl))
                    {
                        // Fallback or error if not configured
                        _logger.LogError("Illuminator:BaseUrl is not configured in appsettings. Cannot construct public URL for attachments.");
                        throw new InvalidOperationException("Illuminator:BaseUrl is not configured.");
                    }
                    var fileUrl = $"{publicBaseUrl}/Attachments/{Uri.EscapeDataString(metadata.RelativePath)}";
                    _logger.LogInformation("Attachment saved to {FileUrl} for session {SessionId}.", fileUrl, sessionId);

                    // 3. Call Illuminator service
                    var description = await _illuminatorClient.DescribeUrlAsync(fileUrl);

                    // 4. Update AttachmentEntity with description
                    var attachmentEntity = await _db.Attachments.FindAsync(metadata.Id);
                    if (attachmentEntity != null)
                    {
                        attachmentEntity.Description = description;
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                        _logger.LogInformation("Attachment {AttachmentId} description updated: {Description}", metadata.Id, description);
                    }
                    else
                    {
                        _logger.LogWarning("Could not find AttachmentEntity with ID {AttachmentId} to update description.", metadata.Id);

                        // If the attachment entity doesn't exist in the DB, create it so we persist metadata and description.
                        var newEntity = new AttachmentEntity
                        {
                            Id = metadata.Id,
                            FileName = metadata.FileName,
                            ContentType = metadata.ContentType,
                            RelativePath = metadata.RelativePath,
                            Size = metadata.Size,
                            UploadedUtc = DateTime.UtcNow,
                            Description = description,
                            SessionId = sessionId
                        };
                        _db.Attachments.Add(newEntity);
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                        _logger.LogInformation("Created AttachmentEntity {AttachmentId} with description.", metadata.Id);
                    }

                    processedContents.Add(new ServerMessageContentPart
                    {
                        AttachmentId = metadata.Id,
                        MediaType = mediaType,
                        Text = contentPart.Text,
                        DataUri = null // DataUri is no longer passed to the LLM context
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process attachment for session {SessionId}. Attaching as raw text.", sessionId);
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