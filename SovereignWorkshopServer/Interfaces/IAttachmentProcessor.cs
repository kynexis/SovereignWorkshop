using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Interfaces
{
    public interface IAttachmentProcessor
    {
        /// <summary>
        /// Processes a CreateMessageRequest contents, saving inline data URIs to the attachment store.
        /// Returns processed ServerMessageContentParts and any newly saved AttachmentMetadata objects.
        /// </summary>
        Task<(List<ServerMessageContentPart> ProcessedContents, List<AttachmentMetadata> NewAttachments)> ProcessAsync(
            CreateMessageRequest req,
            Guid sessionId,
            CancellationToken ct = default);
    }
}