using MEA = Microsoft.Extensions.AI;
using MimeTypeCore;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Storage;



namespace SovereignWorkshopServer.Utils;

/// <summary>
/// Server-side adapter that converts GhostChatMessageDto into a list of MEA.AIContent
/// (TextContent and DataContent). It reads attachments via IAttachmentStore and the
/// configured attachments folder (so it does not depend on desktop IStorageProvider).
/// </summary>
public static class ServerContentPartsBuilder
{
    /// <summary>
    /// Build AI content parts from the DTO. Attachments are loaded from disk using
    /// the provided attachmentStore and basePath. Attachments larger than maxAttachmentBytes
    /// are skipped.
    /// </summary>
    /// <param name="message">DTO message</param>
    /// <param name="attachmentStore">optional attachment metadata store</param>
    /// <param name="attachmentsBasePath">filesystem base path where attachments are stored</param>
    /// <param name="logger">optional logger</param>
    /// <param name="maxAttachmentBytes">size cap in bytes (default 10 MB)</param>
    /// <returns>List of MEA.AIContent ready to be passed to chat clients</returns>
    public static async Task<List<MEA.AIContent>> BuildContentPartsForMessageAsync(
        GhostChatMessageDto message,
        IAttachmentStore? attachmentStore = null,
        string? attachmentsBasePath = null,
        ILogger? logger = null,
        long maxAttachmentBytes = 10L * 1024 * 1024)
    {
        var parts = new List<MEA.AIContent>();

        if (message is null) return parts;

        // 1) Text and Data parts
        if (message.Contents != null)
        {
            foreach (var p in message.Contents)
            {
                if (!string.IsNullOrWhiteSpace(p?.Text))
                {
                    parts.Add(new MEA.TextContent(p.Text));
                }
                if (!string.IsNullOrWhiteSpace(p?.DataUri) && !string.IsNullOrWhiteSpace(p?.MediaType))
                {
                    // The DataUri from the client is already base64 encoded and prefixed with data:;base64,
                    // MEA.DataContent expects the raw base64 string and the media type.
                    // We need to extract the base64 string from the dataUri.
                    parts.Add(new MEA.DataContent(p.DataUri, p.MediaType));                }
            }
        }

        // 2) Attachments referenced by bookmark/id
        if (message.AttachmentBookmarks != null && message.AttachmentBookmarks.Count > 0)
        {
            foreach (var bookmark in message.AttachmentBookmarks)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(bookmark)) continue;

                    // Resolve metadata via store first (preferred)
                    AttachmentMetadata? meta = null;
                    try
                    {
                        if (attachmentStore != null)
                            meta = attachmentStore.Get(bookmark);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogDebug(ex, "AttachmentStore lookup failed for {Bookmark}", bookmark);
                    }

                    string? filePath = null;
                    string fileName = bookmark;
                    string contentType = "application/octet-stream";
                    long size = -1;

                    if (meta != null)
                    {
                        fileName = meta.FileName;
                        contentType = meta.ContentType ?? contentType;
                        filePath = attachmentsBasePath != null ? Path.Combine(attachmentsBasePath, meta.RelativePath) : meta.RelativePath;
                        size = meta.Size;
                    }
                    else
                    {
                        // Fallback: try to find file under attachmentsBasePath with prefix bookmark_
                        if (!string.IsNullOrWhiteSpace(attachmentsBasePath) && Directory.Exists(attachmentsBasePath))
                        {
                            var candidates = Directory.GetFiles(attachmentsBasePath, bookmark + "_*");
                            if (candidates.Length > 0)
                            {
                                filePath = candidates[0];
                                fileName = Path.GetFileName(filePath).Split('_', 2).ElementAtOrDefault(1) ?? fileName;
                                try
                                {
                                    var fi = new FileInfo(filePath);
                                    size = fi.Length;
                                }
                                catch { }
                            }
                        }
                    }

                    if (filePath == null || !File.Exists(filePath))
                    {
                        logger?.LogDebug("Attachment file not found for bookmark {Bookmark} (resolved path: {Path})", bookmark, filePath);
                        continue;
                    }

                    // Enforce size cap if known
                    if (size > 0 && size > maxAttachmentBytes)
                    {
                        logger?.LogInformation("Skipping attachment {FileName}: size {Size} exceeds cap {Cap}", fileName, size, maxAttachmentBytes);
                        continue;
                    }

                    // Read file bytes (up to cap)
                    byte[] bytes;
                    await using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                    {
                        if (fs.Length > maxAttachmentBytes)
                        {
                            logger?.LogInformation("Skipping attachment {FileName}: stream length {Len} exceeds cap", fileName, fs.Length);
                            continue;
                        }

                        var ms = new MemoryStream();
                        await fs.CopyToAsync(ms);
                        bytes = ms.ToArray();
                    }

                    if (bytes == null || bytes.Length == 0)
                    {
                        logger?.LogDebug("Attachment {FileName} produced zero bytes.", fileName);
                        continue;
                    }

                    // Determine media type if unknown
                    try
                    {
                        var detected = MimeTypeMap.GetMimeType(fileName);
                        if (!string.IsNullOrWhiteSpace(detected))
                            contentType = detected;
                    }
                    catch (Exception ex)
                    {
                        logger?.LogDebug(ex, "Mime detection failed for {FileName}", fileName);
                    }

                    // Create data URI base64 (matches earlier MEA.DataContent expectations)
                    var base64 = Convert.ToBase64String(bytes);
                    var dataUri = $"data:{contentType};base64,{base64}";

                    parts.Add(new MEA.DataContent(dataUri, contentType));
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Failed to include attachment '{Bookmark}'", bookmark);
                }
            }
        }

        return parts;
    }
}