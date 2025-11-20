using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Requests;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Interfaces
{
    public interface IAttachmentProcessor
    {
        /// <summary>
        /// Processes a CreateMessageRequest contents, saving inline data URIs to the attachment store
        /// and persisting attachment metadata into the database.
        /// Returns processed ServerMessageContentParts (with AttachmentId populated for saved attachments).
        /// </summary>
        Task<List<ServerMessageContentPart>> ProcessAsync(
            ClientRequestDto req,
            Guid sessionId,
            CancellationToken ct = default);
    }
}