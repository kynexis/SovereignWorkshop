namespace SovereignWorkshopServer.Models;

public sealed record ChatMessageContentPart
{
    public ChatMessageContentPart() { }
    public ChatMessageContentPart(string text, string? dataUri = null, string? mediaType = null)
    {
        Text = text;
        DataUri = dataUri;
        MediaType = mediaType;
    }

    public string Text { get; init; } = string.Empty;
    // Optional: when content part is non-text (attachment inlined), DataUri contains data:{mediaType};base64,...
    public string? DataUri { get; init; }
    public string? MediaType { get; init; }
}
