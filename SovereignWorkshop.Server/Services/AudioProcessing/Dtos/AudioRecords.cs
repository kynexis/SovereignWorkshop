namespace SovereignWorkshop.Server.Services.AudioProcessing.Dtos;

public record AudioMetadata(
    string Channel,
    double StartTime,
    double EndTime,
    double AverageDecibels,
    double PeakDecibels,
    bool IsLoud,
    bool IsSilent
);

public record AudioChannelTracks(
    string? Channel1WavPath,
    string? Channel2WavPath,
    bool IsStereo,
    List<AudioMetadata> AcousticEvents
);