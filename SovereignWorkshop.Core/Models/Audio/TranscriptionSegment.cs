namespace SovereignWorkshop.Core.Models.Audio;

public record TranscriptionSegment(
    string Speaker,
    double StartTime,
    double EndTime,
    string Text
);