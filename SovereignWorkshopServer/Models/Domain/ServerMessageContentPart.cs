namespace SovereignWorkshopServer.Models.Domain;

public sealed record ServerMessageContentPart
{
    public ServerMessageContentPart() { }
    public ServerMessageContentPart(string? text, string? dataUri = null, string? mediaType = null)
    {
        Text = text;
        DataUri = dataUri;
        MediaType = mediaType;
    }

    public string? Text { get; init; }
    // Optional: when content part is non-text (attachment inlined), DataUri contains data:{mediaType};base64,...
    public string? DataUri { get; init; }
    public string? MediaType { get; init; }
    public string? AttachmentId { get; init; }
}
