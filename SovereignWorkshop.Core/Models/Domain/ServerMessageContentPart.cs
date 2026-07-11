namespace SovereignWorkshop.Core.Models.Domain;

public sealed record ServerMessageContentPart
{
    public ServerMessageContentPart() { }
    public ServerMessageContentPart(string? text, string? dataUri = null, string? mediaType = null, string? thinkingText = null)
    {
        Text = text;
        DataUri = dataUri;
        MediaType = mediaType;
        ThinkingText = thinkingText;
    }

    public string? Text { get; init; }
    public string? ThinkingText { get; init; }
    // Optional: when content part is non-text (attachment inlined), DataUri contains data:{mediaType};base64,...
    public string? DataUri { get; init; }
    public string? MediaType { get; init; }
    public string? AttachmentId { get; init; }

    // Optional textual description produced by the Illuminator for attachments.
    // Populated by AttachmentProcessor when available so downstream components
    // (e.g., ContextSynthesizer) can include attachment descriptions in context.
    public string? Description { get; set; }
}
