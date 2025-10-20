namespace SovereignWorkshopServer.Configuration;

public class AttachmentsOptions
{
    public string BasePath { get; set; } = "Attachments";
    public long MaxSizeBytes { get; set; } = 10L * 1024 * 1024;
    public bool ServeFilesFromStatic { get; set; } = true;
}
