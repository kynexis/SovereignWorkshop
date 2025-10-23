using System;
using System.Collections.Generic;
using System.IO; // Add this
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting; // Add this
using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using System.Text.RegularExpressions; // Add this for DataUri parsing

namespace SovereignWorkshopServer.Storage;

public class EfAttachmentStore : IAttachmentStore
{
    private readonly ApplicationDbContext _db;
    private readonly IWebHostEnvironment _webHostEnvironment; // Add this

    public EfAttachmentStore(ApplicationDbContext db, IWebHostEnvironment webHostEnvironment) // Modify constructor
    {
        _db = db;
        _webHostEnvironment = webHostEnvironment; // Assign it
    }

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

    public async Task DeleteAttachmentAsync(string id)
    {
        var attachment = await _db.Attachments.FindAsync(id);
        if (attachment == null)
        {
            // Attachment not found in DB, nothing to delete physically
            return;
        }

        // Construct the full physical path to the attachment file
        var filePath = Path.Combine(_webHostEnvironment.ContentRootPath, attachment.RelativePath);

        if (File.Exists(filePath))
        {
            try
            {
                File.Delete(filePath);
            }
            catch (Exception ex)
            {
                // Log the error, but don't rethrow.
                // The database record will be deleted by cascade, but the physical file might remain.
                // This is a best-effort deletion for the physical file.
                Console.Error.WriteLine($"Error deleting physical attachment file {filePath}: {ex.Message}");
            }
        }
        // Note: The database record for the attachment will be deleted by EF Core's cascade delete
        // when the parent SessionEntity is deleted. We only handle physical file deletion here.
    }

    public async Task<AttachmentMetadata> SaveAttachmentAsync(string base64Data, string fileName, string contentType, Guid? sessionId)
    {
        // Extract base64 content and media type from data URI if it's a full data URI
        string data = base64Data;
        string mediaType = contentType;

        var match = Regex.Match(base64Data, @"^data:(?<mediaType>[^;]+);base64,(?<data>.+)$");
        if (match.Success)
        {
            mediaType = match.Groups["mediaType"].Value;
            data = match.Groups["data"].Value;
        }

        var bytes = Convert.FromBase64String(data);
        var id = Guid.NewGuid().ToString();
        var relativePath = Path.Combine("attachments", sessionId?.ToString() ?? "temp", $"{id}-{fileName}");
        var fullPath = Path.Combine(_webHostEnvironment.ContentRootPath, relativePath);

        // Ensure directory exists
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await File.WriteAllBytesAsync(fullPath, bytes);

        var entity = new AttachmentEntity
        {
            Id = id,
            FileName = fileName,
            ContentType = mediaType,
            RelativePath = relativePath,
            Size = bytes.Length,
            UploadedUtc = DateTime.UtcNow,
            SessionId = sessionId
        };

        _db.Attachments.Add(entity);
        await _db.SaveChangesAsync();

        return new AttachmentMetadata(entity.Id, entity.FileName, entity.ContentType ?? "application/octet-stream", entity.RelativePath, entity.Size, entity.SessionId);
    }
}