using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Services;

public class AttachmentProcessor : IAttachmentProcessor
{
    private readonly IAttachmentStore _attachmentStore;
    private readonly ILogger<AttachmentProcessor> _logger;

    public AttachmentProcessor(IAttachmentStore attachmentStore, ILogger<AttachmentProcessor> logger)
    {
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<(List<ServerMessageContentPart> ProcessedContents, List<AttachmentMetadata> NewAttachments)> ProcessAsync(
        CreateMessageRequest req,
        Guid sessionId,
        CancellationToken ct = default)
    {
        var processedContents = new List<ServerMessageContentPart>();
        var newAttachments = new List<AttachmentMetadata>();

        if (req?.Contents == null) return (processedContents, newAttachments);

        foreach (var contentPart in req.Contents)
        {
            if (!string.IsNullOrWhiteSpace(contentPart.DataUri) && contentPart.DataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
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
                        newAttachments.Add(attachmentMetadata);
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
                        // If store didn't return metadata, fallback to including original content as text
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

        return (processedContents, newAttachments);
    }
}