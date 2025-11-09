using System.Collections.Generic;
using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Storage;

public sealed record AttachmentMetadata(string Id, string FileName, string ContentType, string RelativePath, long Size, Guid? SessionId);

public interface IAttachmentStore
{
    AttachmentMetadata Add(string id, string fileName, string contentType, string relativePath, long size, Guid? sessionId);
    AttachmentMetadata? Get(string id);
    IEnumerable<AttachmentMetadata> List();
    bool Remove(string id);
    Task DeleteAttachmentAsync(string id);
    Task<AttachmentMetadata> SaveAttachmentAsync(string base64Data, string fileName, string contentType, Guid? sessionId);
    Task<byte[]?> ReadAllBytesAsync(string id);
}
