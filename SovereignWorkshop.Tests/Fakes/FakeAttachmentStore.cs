using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Tests.Fakes;

/// <summary>
/// A minimal, no-op implementation of IAttachmentStore for testing purposes.
/// It does not persist any data.
/// </summary>
public class FakeAttachmentStore : IAttachmentStore
{
    public AttachmentMetadata Add(string id, string fileName, string contentType, string relativePath, long size, Guid? sessionId)
    {
        return new AttachmentMetadata(id, fileName, contentType, relativePath, size, sessionId);
    }

    public Task DeleteAttachmentAsync(string id) => Task.CompletedTask;

    public AttachmentMetadata? Get(string id) => null;

    public IEnumerable<AttachmentMetadata> List() => Enumerable.Empty<AttachmentMetadata>();

    public bool Remove(string id) => false;

    public Task<AttachmentMetadata> SaveAttachmentAsync(string base64Data, string fileName, string contentType, Guid? sessionId)
    {
        // Create a deterministic metadata for tests
        var id = Guid.NewGuid().ToString();
        var meta = new AttachmentMetadata(id, fileName, contentType, $"attachments/{id}", 0, sessionId);
        return Task.FromResult(meta);
    }

    public Task<byte[]?> ReadAllBytesAsync(string id) => Task.FromResult<byte[]?>(null);
}