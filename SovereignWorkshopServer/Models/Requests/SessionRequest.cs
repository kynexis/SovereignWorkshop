namespace SovereignWorkshopServer.Models.Requests;

public class SessionRequest
{
    public string? Name { get; set; }
    public string? CurrentGhostIdentity { get; set; }
    public string? SystemInstructions { get; set; }
}
