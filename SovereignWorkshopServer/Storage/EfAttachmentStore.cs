using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Storage;

public class EfAttachmentStore : IAttachmentStore
{
    private readonly ApplicationDbContext _db;

    public EfAttachmentStore(ApplicationDbContext db) => _db = db;

    public AttachmentMetadata Add(string id, string fileName, string contentType, string relativePath, long size, Guid? sessionId)
    {
        var entity = new AttachmentEntity
        {
            Id = id,
            FileName = fileName,
            ContentType = contentType,
            RelativePath = relativePath,
            Size = size,
            UploadedUtc = DateTime.UtcNow,
            SessionId = sessionId
        };

        // synchronous method on interface — save changes but avoid throwing if called in a transaction; do best-effort
        _db.Attachments.Add(entity);
        _db.SaveChanges();

        return new AttachmentMetadata(entity.Id, entity.FileName, entity.ContentType ?? "application/octet-stream", entity.RelativePath, entity.Size, entity.SessionId);
    }

    public AttachmentMetadata? Get(string id)
    {
        var e = _db.Attachments.AsNoTracking().FirstOrDefault(x => x.Id == id);
        return e == null ? null : new AttachmentMetadata(e.Id, e.FileName, e.ContentType ?? "application/octet-stream", e.RelativePath, e.Size, e.SessionId);
    }

    public IEnumerable<AttachmentMetadata> List()
    {
        return _db.Attachments.AsNoTracking().Select(e => new AttachmentMetadata(e.Id, e.FileName, e.ContentType ?? "application/octet-stream", e.RelativePath, e.Size, e.SessionId)).ToList();
    }

    public bool Remove(string id)
    {
        var e = _db.Attachments.Find(id);
        if (e == null) return false;
        _db.Attachments.Remove(e);
        _db.SaveChanges();
        return true;
    }
}