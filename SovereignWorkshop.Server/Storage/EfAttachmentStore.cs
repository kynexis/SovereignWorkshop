using System;
using System.Collections.Generic;
using System.IO; // Add this
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting; // Add this
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;

// Add this for DataUri parsing

namespace SovereignWorkshop.Server.Storage;

public class EfAttachmentStore : IAttachmentStore
{
    private readonly ApplicationDbContext _db;
    private readonly IWebHostEnvironment _webHostEnvironment;
    private readonly ILogger<EfAttachmentStore> _logger;

    public EfAttachmentStore(ApplicationDbContext db, IWebHostEnvironment webHostEnvironment, ILogger<EfAttachmentStore> logger)
    {
        _db = db;
        _webHostEnvironment = webHostEnvironment;
        _logger = logger;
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
        var filePath = Path.Combine(_webHostEnvironment.ContentRootPath, "Attachments", attachment.RelativePath);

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

    public async Task<byte[]?> ReadAllBytesAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        var e = await _db.Attachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id).ConfigureAwait(false);
        if (e == null) return null;

        try
        {
            var attachmentsFolder = Path.Combine(_webHostEnvironment.ContentRootPath, "Attachments");
            var fullPath = Path.Combine(attachmentsFolder, e.RelativePath);
            if (!File.Exists(fullPath)) return null;
            return await File.ReadAllBytesAsync(fullPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read attachment bytes for id={Id}", id);
            return null;
        }
    }

    public async Task<AttachmentMetadata> SaveAttachmentAsync(string base64Data, string fileName, string contentType, Guid? sessionId)
    {
        _logger.LogInformation("Starting SaveAttachmentAsync for file: {FileName}, sessionId: {SessionId}", fileName, sessionId);

        string data = base64Data;
        string mediaType = contentType;

        var match = Regex.Match(base64Data, @"^data:(?<mediaType>[^;]+);base64,(?<data>.+)$");
        if (match.Success)
        {
            mediaType = match.Groups["mediaType"].Value;
            data = match.Groups["data"].Value;
        }

        try
        {
            var bytes = Convert.FromBase64String(data);
            var sanitizedFileName = SanitizeFileName(fileName);

            var existingAttachment = await _db.Attachments
                .FirstOrDefaultAsync(a => a.SessionId == sessionId && a.FileName == sanitizedFileName && a.Size == bytes.Length);

            if (existingAttachment != null)
            {
                _logger.LogInformation("Attachment '{FileName}' with size {Size} already exists for session {SessionId}. Reusing.", sanitizedFileName, bytes.Length, sessionId);
                return new AttachmentMetadata(existingAttachment.Id, existingAttachment.FileName, existingAttachment.ContentType ?? "application/octet-stream", existingAttachment.RelativePath, existingAttachment.Size, existingAttachment.SessionId);
            }

            var id = Guid.NewGuid().ToString();
            var sessionFolder = sessionId?.ToString() ?? "temp";
            var physicalFileName = $"{id}-{sanitizedFileName}";
            var relativePath = Path.Combine(sessionFolder, physicalFileName);
            var attachmentsFolder = Path.Combine(_webHostEnvironment.ContentRootPath, "Attachments");
            var fullPath = Path.Combine(attachmentsFolder, relativePath);

            var directory = Path.GetDirectoryName(fullPath);
            if (directory != null) Directory.CreateDirectory(directory);

            await File.WriteAllBytesAsync(fullPath, bytes);

            var entity = new AttachmentEntity
            {
                Id = id,
                FileName = sanitizedFileName, // Save the sanitized original filename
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
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unexpected error occurred during SaveAttachmentAsync for file: {FileName}", fileName);
            throw;
        }
    }

    private static string SanitizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return "unnamed_file";

        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new string(fileName.Where(c => !invalidChars.Contains(c)).ToArray()).Trim();

        return string.IsNullOrWhiteSpace(sanitized) ? "invalid_name" : sanitized;
    }
}