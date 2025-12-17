namespace SovereignWorkshop.Core.Models.Weaver;

public record SynthResponse
{
    public string SynthesizedContext { get; init; } = string.Empty;
    public int? TokenEstimate { get; init; }
    public bool Truncated { get; init; }
}