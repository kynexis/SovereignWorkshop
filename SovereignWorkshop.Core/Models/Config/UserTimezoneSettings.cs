namespace SovereignWorkshop.Core.Models.Config;

public class UserTimezoneSettings
{
    /// <summary>
    /// IANA timezone identifier (e.g. "America/New_York", "Europe/London", "UTC").
    /// </summary>
    public string? IanaId { get; set; } = "UTC";
}
