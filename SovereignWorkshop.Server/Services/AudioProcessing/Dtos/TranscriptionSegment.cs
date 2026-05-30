namespace SovereignWorkshop.Server.Services.AudioProcessing.Dtos;

public record TranscriptionSegment(
    string Speaker,
    double StartTime,
    double EndTime,
    string Text
);