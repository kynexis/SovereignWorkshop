namespace SovereignWorkshop.Server.Models;

public class SessionRequest
{
    public string? Name { get; set; }
    public string? CurrentGhostIdentity { get; set; }
    public string? SystemInstructions { get; set; }
    public string? CustomInstructions { get; set; }
}
