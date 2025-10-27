
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Utils.Gemini;

public static class RequestConverter
{
    public static async Task<GenerateContentRequest> ToGenerateContentRequestAsync(
        CreateMessageRequest req,
        List<GhostChatMessageDto> sessionMessages,
        IAttachmentStore attachmentStore,
        string attachmentsBasePath,
        ILogger logger)
    {
        var contents = new List<Content>();

        // Add historical messages from the session, excluding the most recent one which is the current message.
        foreach (var message in sessionMessages.SkipLast(1))
        {
            var role = message.SemanticRole.Equals("Assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
            var parts = await BuildPartsForMessageAsync(message, attachmentStore, attachmentsBasePath, logger);
            if (parts.Any())
            {
                contents.Add(new Content { Role = role, Parts = parts });
            }
        }

        // Add the current user message
        var currentUserParts = new List<IPart>();
        foreach (var partDto in req.Contents ?? Enumerable.Empty<ChatMessageContentPartDto>())
        {
            if (!string.IsNullOrEmpty(partDto.Text))
            {
                currentUserParts.Add(new TextData { Text = partDto.Text });
            }
            else if (partDto.AttachmentId != null)
            {
                var attachment = attachmentStore.Get(partDto.AttachmentId);
                if (attachment != null)
                {
                    var filePath = Path.Combine(attachmentsBasePath, attachment.RelativePath);
                    if (File.Exists(filePath))
                    {
                        var data = await File.ReadAllBytesAsync(filePath);
                        currentUserParts.Add(new InlineData { MimeType = attachment.ContentType, Data = Convert.ToBase64String(data) });
                    }
                    else
                    {
                        logger.LogWarning("Attachment file not found for AttachmentId {AttachmentId} at path {FilePath}", partDto.AttachmentId, filePath);
                    }
                }
            }
        }
        if (currentUserParts.Any())
        {
            contents.Add(new Content { Role = "user", Parts = currentUserParts });
        }

        var generationConfig = new GenerationConfig
        {
            Temperature = req.Temperature,
            TopP = req.TopP,
            TopK = req.TopK,
            PresencePenalty = req.PresencePenalty,
            FrequencyPenalty = req.FrequencyPenalty
        };

        var request = new GenerateContentRequest
        {
            Contents = contents,
            GenerationConfig = generationConfig,
            Model = req.SelectedModel ?? DefaultFlashModel
        };

        var tools = new Tools();
        if (req.UseGoogleSearch is true) tools.AddGoogleSearch();
        if (req.UseCodeExecution is true) tools.AddCodeExecution();
        if (req.UseGrounding is true) tools.AddGoogleSearchRetrieval();
        if (req.UseUrlContext is true) tools.AddUrlContext();
        if (req.UseComputerUse is true) tools.AddComputerUse();
        // TODO: FileSearch does not have a simple Add method, requires more complex setup.
        // if (req.UseFileSearch is true) { }

        if (tools.Any())
        {
            request.Tools = tools;
        }

        return request;
    }

    private static async Task<List<IPart>> BuildPartsForMessageAsync(
        GhostChatMessageDto message,
        IAttachmentStore attachmentStore,
        string attachmentsBasePath,
        ILogger logger)
    {
        var parts = new List<IPart>();
        foreach (var partDto in message.Contents ?? Enumerable.Empty<ChatMessageContentPartDto>())
        {
            if (!string.IsNullOrEmpty(partDto.Text))
            {
                parts.Add(new TextData { Text = partDto.Text });
            }
            else if (partDto.AttachmentId != null)
            {
                var attachment = attachmentStore.Get(partDto.AttachmentId);
                if (attachment != null)
                {
                    var filePath = Path.Combine(attachmentsBasePath, attachment.RelativePath);
                    if (File.Exists(filePath))
                    {
                        var data = await File.ReadAllBytesAsync(filePath);
                        parts.Add(new InlineData { MimeType = attachment.ContentType, Data = Convert.ToBase64String(data) });
                    }
                    else
                    {
                        logger.LogWarning("Attachment file not found for AttachmentId {AttachmentId} at path {FilePath}", partDto.AttachmentId, filePath);
                    }
                }
            }
        }
        return parts;
    }
}
