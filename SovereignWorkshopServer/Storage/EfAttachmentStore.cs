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

    public async Task<AttachmentMetadata> SaveAttachmentAsync(string base64Data, string fileName, string contentType, Guid? sessionId)
    {
        _logger.LogInformation("Starting SaveAttachmentAsync for file: {FileName}, sessionId: {SessionId}", fileName, sessionId);

        string data = base64Data;
        string mediaType = contentType;
        string? relativePath = null; // Declare here

        var match = Regex.Match(base64Data, @"^data:(?<mediaType>[^;]+);base64,(?<data>.+)$");
        if (match.Success)
        {
            mediaType = match.Groups["mediaType"].Value;
            data = match.Groups["data"].Value;
            _logger.LogDebug("Extracted mediaType: {MediaType} from Data URI.", mediaType);
        }
        else
        {
            _logger.LogDebug("Data is not a full Data URI, using provided contentType: {ContentType}", contentType);
        }

        try
        {
            var bytes = Convert.FromBase64String(data);
            _logger.LogDebug("Converted base64 string to {BytesLength} bytes.", bytes.Length);

            // Check for existing attachment by name and size in the same session
            var existingAttachment = await _db.Attachments
                .FirstOrDefaultAsync(a => a.SessionId == sessionId && a.FileName == fileName && a.Size == bytes.Length);

            if (existingAttachment != null)
            {
                _logger.LogInformation("Attachment '{FileName}' with size {Size} already exists for session {SessionId}. Reusing.", fileName, bytes.Length, sessionId);
                return new AttachmentMetadata(existingAttachment.Id, existingAttachment.FileName, existingAttachment.ContentType ?? "application/octet-stream", existingAttachment.RelativePath, existingAttachment.Size, existingAttachment.SessionId);
            }

            var id = Guid.NewGuid().ToString();
            var attachmentsFolder = Path.Combine(_webHostEnvironment.ContentRootPath, "Attachments");
            var sessionFolder = Path.Combine(attachmentsFolder, sessionId?.ToString() ?? "temp");
            relativePath = Path.Combine(sessionId?.ToString() ?? "temp", $"{id}-{fileName}"); // Assign here
            var fullPath = Path.Combine(attachmentsFolder, relativePath);

            _logger.LogDebug("Attachment path raw: {RelativePath}, full: {FullPath}", relativePath, fullPath);

            // Ensure directory exists
            var directory = Path.GetDirectoryName(fullPath);
            if (directory == null)
            {
                _logger.LogError("Failed to get directory name for fullPath: {FullPath}", fullPath);
                throw new InvalidOperationException($"Could not determine directory for path: {fullPath}");
            }

            Directory.CreateDirectory(directory);
            _logger.LogDebug("Ensured directory exists: {Directory}", directory);

            await File.WriteAllBytesAsync(fullPath, bytes);
            _logger.LogInformation("Successfully wrote {BytesLength} bytes to file: {FullPath}", bytes.Length, fullPath);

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
            _logger.LogInformation("Attachment metadata saved to database. Attachment ID: {AttachmentId}", entity.Id);

            return new AttachmentMetadata(entity.Id, entity.FileName, entity.ContentType ?? "application/octet-stream", entity.RelativePath, entity.Size, entity.SessionId);
        }
        catch (FormatException fex)
        {
            _logger.LogError(fex, "Base64 string format exception during SaveAttachmentAsync for file: {FileName}", fileName);
            throw; // Rethrow to propagate the 500 error with details
        }
        catch (UnauthorizedAccessException uaex)
        {
            _logger.LogError(uaex, "Unauthorized access exception during SaveAttachmentAsync. Check file system permissions for path: {ContentRootPath}", _webHostEnvironment.ContentRootPath);
            throw;
        }
        catch (IOException ioex)
        {
            _logger.LogError(ioex, "IO exception during SaveAttachmentAsync for file: {FileName}, path: {FullPath}", fileName, Path.Combine(_webHostEnvironment.ContentRootPath, relativePath ?? "unknown_path")); // Use null-coalescing for relativePath
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unexpected error occurred during SaveAttachmentAsync for file: {FileName}", fileName);
            throw;
        }
    }
}