using System.Collections.Concurrent;

namespace SovereignWorkshopServer.Storage;

public sealed record AttachmentMetadata(string Id, string FileName, string ContentType, string RelativePath, long Size);

public interface IAttachmentStore
{
    AttachmentMetadata Add(string id, string fileName, string contentType, string relativePath, long size);
    AttachmentMetadata? Get(string id);
    IEnumerable<AttachmentMetadata> List();
    bool Remove(string id);
}

public class InMemoryAttachmentStore : IAttachmentStore
{
    private readonly ConcurrentDictionary<string, AttachmentMetadata> _meta = new();

    public AttachmentMetadata Add(string id, string fileName, string contentType, string relativePath, long size)
    {
        var md = new AttachmentMetadata(id, fileName, contentType, relativePath, size);
        _meta[id] = md;
        return md;
    }

    public AttachmentMetadata? Get(string id) => _meta.TryGetValue(id, out var md) ? md : null;
    public IEnumerable<AttachmentMetadata> List() => _meta.Values;
    public bool Remove(string id) => _meta.TryRemove(id, out _);
}
