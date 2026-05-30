namespace SovereignWorkshop.Server.Services.AudioProcessing.Dtos;

public record AudioMetadata(
    string Role, // "Agent" or "Customer"
    double StartTime,
    double EndTime,
    double AverageDecibels,
    double PeakDecibels,
    bool IsLoud,
    bool IsSilent
);

public record AudioChannelTracks(
    string? AgentWavPath,
    string? CustomerWavPath,
    bool IsStereo,
    List<AudioMetadata> AcousticEvents
);