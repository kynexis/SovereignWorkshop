using Mscc.GenerativeAI;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Utils.Converters;

public static class GeminiRequestConverter
{
    public static async Task<GenerateContentRequest> ToGenerateContentRequestAsync(
        ClientRequestDto req,
        List<ServerMessage> sessionMessages,
        IAttachmentStore attachmentStore,
        string attachmentsBasePath,
        ILogger logger)
    {
        var contents = new List<Content>();

        // If the client supplied top-level system instructions, add them first as a system message.
        if (!string.IsNullOrWhiteSpace(req.systemInstructions))
        {
            contents.Add(new Content
            {
                Role = "system",
                Parts = new List<IPart> { new TextData { Text = req.systemInstructions } }
            });
        }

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
        foreach (var partDto in req.contents ?? Enumerable.Empty<ServerMessageContentPart>())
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
                        currentUserParts.Add(new InlineData
                            { MimeType = attachment.ContentType, Data = Convert.ToBase64String(data) });
                    }
                    else
                    {
                        logger.LogWarning(
                            "Attachment file not found for AttachmentId {AttachmentId} at path {FilePath}",
                            partDto.AttachmentId, filePath);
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
            // Map core prompt settings from client modelSettings (if present)
            Temperature = req.modelSettings?.prompt?.temperature,
            TopP = req.modelSettings?.prompt?.topP,
        };

        var request = new GenerateContentRequest
        {
            Contents = contents,
            GenerationConfig = generationConfig,
            Model = DefaultFlashModel,
        };

        var tools = new Tools();
        if (req.modelSettings?.tools?.useGoogleSearch == true) tools.AddGoogleSearch();
        if (req.modelSettings?.tools?.useCodeExecution == true) tools.AddCodeExecution();
        if (req.modelSettings?.tools?.useGrounding == true) tools.AddGoogleSearchRetrieval();
        if (req.modelSettings?.tools?.useUrlContext == true) tools.AddUrlContext();
        if (req.modelSettings?.tools?.useComputerUse == true) tools.AddComputerUse();
        // FileSearch does not have a simple Add method, requires more complex setup.
        // if (req.UseFileSearch is true) { }

        if (tools.Any())
        {
            request.Tools = tools;
        }

        return request;
    }

    private static async Task<List<IPart>> BuildPartsForMessageAsync(
        ServerMessage serverMessage,
        IAttachmentStore attachmentStore,
        string attachmentsBasePath,
        ILogger logger)
    {
        var parts = new List<IPart>();
        foreach (var partDto in serverMessage.Contents ?? Enumerable.Empty<ServerMessageContentPart>())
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
                        parts.Add(new InlineData
                            { MimeType = attachment.ContentType, Data = Convert.ToBase64String(data) });
                    }
                    else
                    {
                        logger.LogWarning(
                            "Attachment file not found for AttachmentId {AttachmentId} at path {FilePath}",
                            partDto.AttachmentId, filePath);
                    }
                }
            }
        }

        return parts;
    }
}