using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Services.AudioProcessing;

namespace SovereignWorkshop.Server.Services;

public class AttachmentProcessor : IAttachmentProcessor
{
    private readonly IAttachmentStore _attachmentStore;
    private readonly ILogger<AttachmentProcessor> _logger;
    private readonly ApplicationDbContext _db;
    private readonly AttachmentsOptions _attachmentOptions;
    private readonly IConfiguration _configuration;
    private readonly CallCenterQaSynthesizer _qaSynthesizer;

    public AttachmentProcessor(
        IAttachmentStore attachmentStore,
        ILogger<AttachmentProcessor> logger,
        ApplicationDbContext db,
        IOptions<AttachmentsOptions> attachmentOptions,
        IConfiguration configuration,
        CallCenterQaSynthesizer qaSynthesizer)
    {
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _attachmentOptions = attachmentOptions.Value ?? throw new ArgumentNullException(nameof(attachmentOptions));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _qaSynthesizer = qaSynthesizer ?? throw new ArgumentNullException(nameof(qaSynthesizer));
    }
    
    private static readonly Regex Base64ImageRegex = new(
        @"data:image\/[a-zA-Z0-9.-]+;base64,[a-zA-Z0-9+\/=\s\r\n""']+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public async Task<List<ServerMessageContentPart>> ProcessAsync(
        ClientRequestDto req,
        Guid sessionId,
        CancellationToken ct = default)
    {
        var processedContents = new List<ServerMessageContentPart>();

        if (req?.contents == null) return processedContents;

        foreach (var contentPart in req.contents)
        {
            if (!string.IsNullOrWhiteSpace(contentPart.DataUri) &&
                contentPart.DataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var base64Data = contentPart.DataUri;
                    var mediaType = contentPart.MediaType ?? "application/octet-stream";
                    var filename = !string.IsNullOrWhiteSpace(contentPart.Text)
                        ? contentPart.Text
                        : Guid.NewGuid().ToString();
                    filename = Path.ChangeExtension(filename, GetFileExtensionFromMediaType(mediaType));
                    
                    var isTextual = mediaType != null &&
                                    (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                                     || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                                     || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
                                     || mediaType.Equals("application/javascript", StringComparison.OrdinalIgnoreCase)
                                     || mediaType.Equals("application/x-sh", StringComparison.OrdinalIgnoreCase));
                    
                    var isAudio = mediaType != null &&
                                  (mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase));
                    
                    // 1. Save attachment to file system and DB
                    var metadata = await _attachmentStore.SaveAttachmentAsync(base64Data, filename, mediaType, sessionId);

                    // 2. Identify file types and extract contents
                    string? description = null;

                    var basePath = _attachmentOptions.BasePath ?? "Attachments";
                    if (!Path.IsPathRooted(basePath))
                    {
                        basePath = Path.Combine(Directory.GetCurrentDirectory(), basePath);
                    }
                    var localFullPath = Path.GetFullPath(Path.Combine(basePath, metadata.RelativePath));

                    if (isTextual)
                    {
                        try
                        {
                            if (File.Exists(localFullPath))
                            {
                                var fileText = await File.ReadAllTextAsync(localFullPath, ct).ConfigureAwait(false);
            
                                // Clean base64 image strings to protect your database size and avoid prompt parser issues
                                description = Base64ImageRegex.Replace(fileText, "[REDACTED BASE64 IMAGE DATA]");
            
                                _logger.LogDebug("Extracted textual attachment content for {FileName}, length: {Len}", filename, description.Length);
                            }
                        }
                        catch (Exception exText)
                        {
                            _logger.LogWarning(exText, "Failed to read textual attachment at path relative to {RelativePath}", metadata.RelativePath);
                        }
                    }
                    else if (isAudio)
                    {
                        try
                        {
                            if (File.Exists(localFullPath))
                            {
                                _logger.LogInformation("Audio file detected inline. Initiating call center QA STT and acoustic metrics pipeline on {FileName}", filename);
                                var cacheDirectory = Path.Combine(basePath, "AudioCache", metadata.Id.ToString());
                                
                                description = await _qaSynthesizer.GenerateStructuredTranscriptForLlmAsync(localFullPath, cacheDirectory);
                                _logger.LogInformation("Successfully generated structured audio transcription for inline {FileName}", filename);
                            }
                        }
                        catch (Exception exAudio)
                        {
                            _logger.LogError(exAudio, "Failed to run audio QA pipeline on {FileName}", filename);
                        }
                    }

                    // 3. Create or update AttachmentEntity
                    var attachmentEntity = await _db.Attachments.FindAsync(metadata.Id);
                    if (attachmentEntity != null)
                    {
                        attachmentEntity.Description = description;
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var newEntity = new AttachmentEntity
                        {
                            Id = metadata.Id,
                            FileName = metadata.FileName,
                            ContentType = metadata.ContentType,
                            RelativePath = metadata.RelativePath,
                            Size = metadata.Size,
                            UploadedUtc = DateTime.UtcNow,
                            Description = description,
                            SessionId = sessionId
                        };
                        _db.Attachments.Add(newEntity);
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }

                    processedContents.Add(new ServerMessageContentPart
                    {
                        AttachmentId = metadata.Id,
                        Description = description,
                        MediaType = mediaType,
                        Text = contentPart.Text,
                        DataUri = null
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process attachment for session {SessionId}. Preserving as raw text fallback.", sessionId);
                    processedContents.Add(new ServerMessageContentPart
                    {
                        Text = contentPart.Text,
                        DataUri = contentPart.DataUri,
                        MediaType = contentPart.MediaType
                    });
                }
            }
            else
            {
                // No inline DataUri -> Check if this is a pre-uploaded attachment that requires content extraction
                string? description = null;

                if (!string.IsNullOrWhiteSpace(contentPart.AttachmentId) && 
                    Guid.TryParse(contentPart.AttachmentId, out var attachmentGuid))
                {
                    try
                    {
                        var attachmentEntity = await _db.Attachments.FindAsync(attachmentGuid);
                        if (attachmentEntity != null)
                        {
                            description = attachmentEntity.Description;

                            if (string.IsNullOrWhiteSpace(description))
                            {
                                var mediaType = attachmentEntity.ContentType ?? contentPart.MediaType;
                                var filename = attachmentEntity.FileName ?? contentPart.Text ?? "Document";

                                var isTextual = mediaType != null &&
                                                (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                                                 || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                                                 || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
                                                 || mediaType.Equals("application/javascript", StringComparison.OrdinalIgnoreCase)
                                                 || mediaType.Equals("application/x-sh", StringComparison.OrdinalIgnoreCase));

                                var isAudio = mediaType != null &&
                                               (mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase));

                                var basePath = _attachmentOptions.BasePath ?? "Attachments";
                                if (!Path.IsPathRooted(basePath))
                                {
                                    basePath = Path.Combine(Directory.GetCurrentDirectory(), basePath);
                                }
                                var localFullPath = Path.GetFullPath(Path.Combine(basePath, attachmentEntity.RelativePath));

                                if (isTextual && File.Exists(localFullPath))
                                {
                                    var fileText = await File.ReadAllTextAsync(localFullPath, ct).ConfigureAwait(false);
                                    description = fileText;
                                    _logger.LogDebug("Extracted pre-uploaded textual content for {FileName}, length: {Len}", filename, fileText.Length);
                                    
                                    attachmentEntity.Description = description;
                                    await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                                }
                                else if (isAudio && File.Exists(localFullPath))
                                {
                                    _logger.LogInformation("Pre-uploaded audio file detected. Initiating call center QA STT and acoustic metrics pipeline on {FileName}", filename);
                                    var cacheDirectory = Path.Combine(basePath, "AudioCache", attachmentEntity.Id.ToString());

                                    description = await _qaSynthesizer.GenerateStructuredTranscriptForLlmAsync(localFullPath, cacheDirectory);
                                    _logger.LogInformation("Successfully generated structured audio transcription for pre-uploaded {FileName}", filename);

                                    attachmentEntity.Description = description;
                                    await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                                }
                            }
                        }
                    }
                    catch (Exception exPre)
                    {
                        _logger.LogError(exPre, "Failed to extract content for pre-uploaded attachment {AttachmentId}", contentPart.AttachmentId);
                    }
                }

                processedContents.Add(new ServerMessageContentPart
                {
                    Text = contentPart.Text,
                    DataUri = contentPart.DataUri,
                    MediaType = contentPart.MediaType,
                    AttachmentId = contentPart.AttachmentId,
                    Description = description
                });
            }
        }

        return processedContents;
    }

    private static string GetFileExtensionFromMediaType(string mediaType)
    {
        return mediaType.ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/webp" => ".webp",
            "application/pdf" => ".pdf",
            "text/plain" => ".txt",
            "text/html" => ".html",
            "text/markdown" => ".md",
            "text/x-csharp" => ".cs",
            "text/x-c" => ".c",
            "text/x-c++" => ".cpp",
            "text/x-java" => ".java",
            "text/x-python" => ".py",
            "text/x-javascript" => ".js",
            "text/x-typescript" => ".ts",
            "application/json" => ".json",
            "application/xml" => ".xml",
            "application/javascript" => ".javascript",
            "application/x-sh" => ".sh",
            
            // Audio formats (with extended WAV MIME types mapped correctly)
            "audio/wav" => ".wav",
            "audio/wave" => ".wav",
            "audio/x-wav" => ".wav",
            "audio/vnd.wave" => ".wav",
            "audio/vnd.wav" => ".wav",
            "audio/mpeg" => ".mp3",
            "audio/mp3" => ".mp3",
            "audio/ogg" => ".ogg",
            "audio/m4a" => ".m4a",
            _ => ".bin"
        };
    }
}