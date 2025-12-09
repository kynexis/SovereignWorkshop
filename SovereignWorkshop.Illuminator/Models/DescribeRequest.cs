namespace SovereignWorkshop.Illuminator.Models;

/// <summary>
/// Represents the request body for the describe endpoint, containing the URL of the file to process.
/// </summary>
public sealed record DescribeRequest
{
    public string? FileUrl { get; init; }
}
