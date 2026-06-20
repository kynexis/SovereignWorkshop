namespace SovereignWorkshop.Core.Configuration;

public sealed class TtsOptions
{
    public string BaseUrl { get; set; } = "http://archivist:4123";
    public bool Enabled { get; set; } = false;
    public int TimeoutSeconds { get; set; } = 120;
}
