namespace SovereignWorkshop.Server.Services.AudioProcessing.Dtos;

public sealed class TtsAudioResult
{
    public byte[] PcmData { get; set; } = Array.Empty<byte>();
    public int SampleRate { get; set; }
    public int BitsPerSample { get; set; }
    public int Channels { get; set; }
}
