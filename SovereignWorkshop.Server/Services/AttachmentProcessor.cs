using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Storage;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Hubs;

namespace SovereignWorkshop.Server.Services;

public class AttachmentProcessor : IAttachmentProcessor
{
    private readonly IAttachmentStore _attachmentStore;
    private readonly ILogger<AttachmentProcessor> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IIlluminatorClient _illuminatorClient;
    private readonly AttachmentsOptions _attachmentOptions;
    private readonly IConfiguration _configuration;
    private readonly WorkshopModeService _workshopModeService;
    private readonly IHubContext<ChatHub> _hubContext;

    public AttachmentProcessor(
        IAttachmentStore attachmentStore,
        ILogger<AttachmentProcessor> logger,
        ApplicationDbContext db,
        IIlluminatorClient illuminatorClient,
        IOptions<AttachmentsOptions> attachmentOptions,
        IConfiguration configuration,
        WorkshopModeService workshopModeService,
        IHubContext<ChatHub> hubContext)
    {
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _illuminatorClient = illuminatorClient ?? throw new ArgumentNullException(nameof(illuminatorClient));
        _attachmentOptions = attachmentOptions.Value ?? throw new ArgumentNullException(nameof(attachmentOptions));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _workshopModeService = workshopModeService ?? throw new ArgumentNullException(nameof(workshopModeService));
        _hubContext = hubContext ?? throw new ArgumentNullException(nameof(hubContext));

        // Subscribe to mode changes so this service can (a) react if needed and (b) broadcast a notification.
        // Use a safe non-blocking handler to avoid throwing from an event subscriber.
        _workshopModeService.OnModeChanged += (m) =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var msgText = $"Operational mode changed to {m}";
                    var notification = new ServerMessage
                    {
                        Id = Guid.NewGuid(),
                        SessionId = Guid.Empty, // global notification
                        SemanticRole = "notification",
                        Contents = new List<ServerMessageContentPart>
                            { new ServerMessageContentPart { Text = msgText } },
                        CreatedUtc = DateTime.UtcNow,
                        IsForModel = false,
                        IsTransient = true
                    };

                    // Broadcast to all connected clients. Use empty string for session id so clients can handle global messages.
                    await _hubContext.Clients.All.SendAsync("MessageAdded", notification, string.Empty,
                        notification.ClientMessageId);
                }
                catch (Exception ex)
                {
                    try
                    {
                        // If broadcasting fails, attempt to send an 'error' notification so UI still sees the problem.
                        var errText = $"Failed to broadcast mode change to {_workshopModeService.CurrentMode}: {ex.Message}";
                        var errMsg = new ServerMessage
                        {
                            Id = Guid.NewGuid(),
                            SessionId = Guid.Empty,
                            SemanticRole = "error",
                            Contents = new List<ServerMessageContentPart>
                                { new ServerMessageContentPart { Text = errText } },
                            CreatedUtc = DateTime.UtcNow,
                            IsForModel = false,
                            IsTransient = true
                        };
                        await _hubContext.Clients.All.SendAsync("MessageAdded", errMsg, string.Empty,
                            errMsg.ClientMessageId);
                    }
                    catch
                    {
                        // suppress to avoid bringing down the event thread
                        _logger.LogDebug(ex,
                            "Failed to broadcast mode change and failed to send fallback error notification.");
                    }
                }
            });
        };
    }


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
                    var base64Data = contentPart.DataUri; // SaveAttachmentAsync expects full DataUri
                    var mediaType = contentPart.MediaType ?? "application/octet-stream";
                    var filename = !string.IsNullOrWhiteSpace(contentPart.Text)
                        ? contentPart.Text
                        : Guid.NewGuid().ToString();
                    filename = Path.ChangeExtension(filename, GetFileExtensionFromMediaType(mediaType));

                    // 1. Save attachment to file system and DB
                    var metadata =
                        await _attachmentStore.SaveAttachmentAsync(base64Data, filename, mediaType, sessionId);

                    // 2. Construct public URL
                    // 2A. Attempt to upload saved file to the Illuminator service so System B will host it.
                    //    IlluminatorClient.UploadAttachmentAsync will return a public URL (hosted on System B) if successful.
                    string? fileUrl = null;
                    string? description = null;
                    try
                    {
                        // metadata.RelativePath should be the relative path created by IAttachmentStore; compose full local path
                        // Ensure we use an absolute physical path so IlluminatorClient can open the file stream.
                        // If BasePath is relative, treat it as relative to the application's content root (current directory).
                        var basePath = _attachmentOptions.BasePath ?? "Attachments";
                        if (!Path.IsPathRooted(basePath))
                        {
                            basePath = Path.Combine(Directory.GetCurrentDirectory(), basePath);
                        }

                        var localFullPath = Path.GetFullPath(Path.Combine(basePath, metadata.RelativePath));

                        if (!File.Exists(localFullPath))
                        {
                            _logger.LogWarning(
                                "Local attachment file not found at path {LocalFullPath} (metadata.RelativePath={RelativePath}).",
                                localFullPath, metadata.RelativePath);
                            throw new FileNotFoundException("Attachment file not found", localFullPath);
                        }

                        _logger.LogDebug("Preparing local file for Illuminator. Local path: {LocalFullPath}",
                            localFullPath);

                        // If illuminator is disabled by current mode/configuration, skip contacting it.
                        // Prefer runtime mode: Mode3 enables remote illuminator processing.
                        var illuminatorEnabledByConfig = _configuration.GetValue<bool>("Illuminator:Enabled");
                        var illuminatorEnabledByMode = _workshopModeService.CurrentMode == WorkshopMode.Mode3;
                        var illuminatorActive = illuminatorEnabledByConfig || illuminatorEnabledByMode;

                        // For textual files we will attempt to read them and provide textual content instead of calling Illuminator.
                        var isTextual = mediaType != null &&
                                        (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                                         || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                                         || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
                                         || mediaType.Equals("application/javascript",
                                             StringComparison.OrdinalIgnoreCase)
                                         || mediaType.Equals("application/x-sh", StringComparison.OrdinalIgnoreCase));

                        // prepare placeholders
                        string? contentPartDescription = null;
                        string? resolvedFileUrl = null; // cache to avoid multiple calls

                        if (!illuminatorActive)
                        {
                            _logger.LogInformation(
                                "Illuminator inactive (mode/config). Skipping remote processing for {LocalFullPath}",
                                localFullPath);
                            if (isTextual)
                            {
                                try
                                {
                                    var fileText = await File.ReadAllTextAsync(localFullPath, ct).ConfigureAwait(false);
                                    var preview = fileText.Length > 8192 ? fileText.Substring(0, 8192) : fileText;
                                    _logger.LogDebug(
                                        "Read textual attachment for description length {Len} for {LocalFullPath}",
                                        preview.Length, localFullPath);
                                    contentPartDescription = preview;
                                    description = contentPartDescription;
                                }
                                catch (Exception exText)
                                {
                                    _logger.LogWarning(exText, "Failed to read textual attachment at {LocalFullPath}",
                                        localFullPath);
                                }
                            }
                            else
                            {
                                _logger.LogDebug(
                                    "Non-textual file and illuminator inactive; not generating remote URL for {LocalFullPath}",
                                    localFullPath);
                            }
                        }
                        else
                        {
                            // Illuminator active -> only send non-textual files to the Illuminator
                            if (!isTextual)
                            {
                                // Attempt to obtain a single resolved file URL (local URI preferred), cache it to avoid duplicate calls.
                                resolvedFileUrl = await _illuminatorClient.GetLocalFileUriAsync(localFullPath, ct)
                                    .ConfigureAwait(false);
                                if (string.IsNullOrWhiteSpace(resolvedFileUrl))
                                {
                                    _logger.LogDebug(
                                        "GetLocalFileUriAsync returned null; falling back to UploadAttachmentAsync for {LocalFullPath}",
                                        localFullPath);
                                    resolvedFileUrl = await _illuminatorClient.UploadAttachmentAsync(localFullPath, ct)
                                        .ConfigureAwait(false);
                                }

                                if (!string.IsNullOrWhiteSpace(resolvedFileUrl))
                                {
                                    _logger.LogInformation("Using Illuminator file URL: {FileUrl}", resolvedFileUrl);
                                    try
                                    {
                                        description = await _illuminatorClient.DescribeUrlAsync(resolvedFileUrl);
                                    }
                                    catch (Exception exDesc)
                                    {
                                        _logger.LogWarning(exDesc, "DescribeUrlAsync failed for {FileUrl}",
                                            resolvedFileUrl);
                                        // keep description null so caller can decide fallback behavior
                                    }
                                }
                                else
                                {
                                    _logger.LogError(
                                        "Both local URI resolution and upload to Illuminator failed for local file {LocalFullPath}",
                                        localFullPath);
                                    throw new InvalidOperationException(
                                        "Failed to resolve or upload attachment for Illuminator processing.");
                                }
                            }
                            else
                            {
                                _logger.LogDebug(
                                    "Attachment appears textual and will not be sent to Illuminator. Local path: {LocalFullPath}",
                                    localFullPath);
                                // For textual with illuminator enabled we still prefer local textual content as description
                                try
                                {
                                    var fileText = await File.ReadAllTextAsync(localFullPath, ct).ConfigureAwait(false);
                                    var preview = fileText.Length > 8192 ? fileText.Substring(0, 8192) : fileText;
                                    contentPartDescription = preview;
                                    description = contentPartDescription;
                                }
                                catch (Exception exText)
                                {
                                    _logger.LogWarning(exText, "Failed to read textual attachment at {LocalFullPath}",
                                        localFullPath);
                                }
                            }
                        }

                        // If we resolved a file URL earlier, use it as the canonical fileUrl value.
                        if (!string.IsNullOrWhiteSpace(resolvedFileUrl))
                        {
                            fileUrl = resolvedFileUrl;
                        }
                    }
                    catch (Exception exUpload)
                    {
                        _logger.LogError(exUpload,
                            "Upload to Illuminator failed for attachment {AttachmentId}. Aborting attachment processing. LocalPath attempt: {AttemptPath}",
                            metadata.Id, exUpload is FileNotFoundException fnf ? fnf.FileName : null);
                        throw; // bubble up so the caller/handler can observe the failure
                    }

                    // 4. Update AttachmentEntity with description
                    var attachmentEntity = await _db.Attachments.FindAsync(metadata.Id);
                    if (attachmentEntity != null)
                    {
                        // Save the remote URL (Illuminator-hosted) if different from local relative path
                        if (!string.IsNullOrWhiteSpace(fileUrl))
                        {
                            attachmentEntity.RemoteUrl = fileUrl;
                        }

                        // Persist the description (could be null if none was produced)
                        attachmentEntity.Description = description;
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                        _logger.LogInformation("Attachment {AttachmentId} description updated: {Description}",
                            metadata.Id, description);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Could not find AttachmentEntity with ID {AttachmentId} to update description.",
                            metadata.Id);

                        // If the attachment entity doesn't exist in the DB, create it so we persist metadata and description.
                        var newEntity = new AttachmentEntity
                        {
                            Id = metadata.Id,
                            FileName = metadata.FileName,
                            ContentType = metadata.ContentType,
                            RelativePath = metadata.RelativePath,
                            RemoteUrl = fileUrl,
                            Size = metadata.Size,
                            UploadedUtc = DateTime.UtcNow,
                            Description = description,
                            SessionId = sessionId
                        };
                        _db.Attachments.Add(newEntity);
                        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                        _logger.LogInformation("Created AttachmentEntity {AttachmentId} with description.",
                            metadata.Id);
                    }

                    processedContents.Add(new ServerMessageContentPart
                    {
                        AttachmentId = metadata.Id,
                        Description = description,
                        MediaType = mediaType,
                        Text = contentPart.Text,
                        DataUri = null // DataUri is no longer passed to the LLM context
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process attachment for session {SessionId}. Attaching as raw text.",
                        sessionId);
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
                // No inline data -> keep as-is (this might be a text-only part or an already processed attachment)
                processedContents.Add(new ServerMessageContentPart
                {
                    Text = contentPart.Text,
                    DataUri = contentPart.DataUri,
                    MediaType = contentPart.MediaType,
                    AttachmentId = contentPart.AttachmentId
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
            "application/json" => ".json",
            _ => ".bin" // Default binary extension
        };
    }
}