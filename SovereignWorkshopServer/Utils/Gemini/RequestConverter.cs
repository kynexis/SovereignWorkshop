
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

        // Add historical messages from the session
        foreach (var message in sessionMessages)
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
        foreach (var partDto in req.Contents)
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
            Temperature = (float?)req.Temperature,
            TopP = (float?)req.TopP,
            TopK = req.TopK,
            PresencePenalty = (float?)req.PresencePenalty,
            FrequencyPenalty = (float?)req.FrequencyPenalty
        };

        var request = new GenerateContentRequest
        {
            Contents = contents,
            GenerationConfig = generationConfig
        };

        Action<Tool> addTool = (tool) =>
        {
            request.Tools ??= new Tools();
            var toolsType = request.Tools.GetType();
            var listProp = toolsType.GetProperties()
                .FirstOrDefault(p => p.PropertyType.IsGenericType
                                     && (p.PropertyType.GetGenericTypeDefinition() == typeof(List<>) || p.PropertyType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>)))
                                     && p.PropertyType.GetGenericArguments()[0] == typeof(Tool));
            if (listProp != null)
            {
                var current = listProp.GetValue(request.Tools);
                if (current == null)
                {
                    var listInstance = Activator.CreateInstance(listProp.PropertyType);
                    listProp.SetValue(request.Tools, listInstance);
                    current = listInstance;
                }
                if (current != null)
                {
                    var addMethod = current.GetType().GetMethod("Add");
                    addMethod?.Invoke(current, new object[] { tool });
                }
            }
        };

        if (req.UseGoogleSearch is true) addTool(new Tool { GoogleSearch = new GoogleSearch() });
        if (req.UseCodeExecution is true) addTool(new Tool { CodeExecution = new ToolCodeExecution() });
        if (req.UseGrounding is true) addTool(new Tool { GoogleSearchRetrieval = new GoogleSearchRetrieval() });
        if (req.UseUrlContext is true) addTool(new Tool { UrlContext = new UrlContext() });
        if (req.UseComputerUse is true) addTool(new Tool { ComputerUse = new ComputerUse() });
        if (req.UseFileSearch is true) addTool(new Tool { FileSearch = new FileSearch() });

        return request;
    }

    private static async Task<List<IPart>> BuildPartsForMessageAsync(
        GhostChatMessageDto message,
        IAttachmentStore attachmentStore,
        string attachmentsBasePath,
        ILogger logger)
    {
        var parts = new List<IPart>();
        foreach (var partDto in message.Contents)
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
