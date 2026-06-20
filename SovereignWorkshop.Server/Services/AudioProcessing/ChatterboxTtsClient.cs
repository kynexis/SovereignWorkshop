using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Server.Services.AudioProcessing.Dtos;

namespace SovereignWorkshop.Server.Services.AudioProcessing;

public sealed class ChatterboxTtsClient
{
    readonly HttpClient _http;
    readonly ILogger<ChatterboxTtsClient> _logger;
    readonly TtsOptions _options;

    const int MaxChunkChars = 2800;

    public ChatterboxTtsClient(
        IHttpClientFactory factory,
        IOptions<TtsOptions> options,
        ILogger<ChatterboxTtsClient> logger)
    {
        _http = factory.CreateClient("ChatterboxTts");
        _options = options.Value;
        _logger = logger;
    }

    public async Task<TtsAudioResult> GenerateAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new TtsAudioResult();

        text = text.Trim();
        if (text.Length <= MaxChunkChars)
        {
            return await GenerateChunkAsync(text, ct).ConfigureAwait(false);
        }

        var chunks = SplitIntoChunks(text);
        _logger.LogInformation("TTS: splitting {TextLength} chars into {ChunkCount} chunks for Chatterbox.", text.Length, chunks.Count);

        var result = new TtsAudioResult();
        var totalBytes = 0;

        for (int i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var chunkResult = await GenerateChunkAsync(chunks[i], ct).ConfigureAwait(false);
            totalBytes += chunkResult.PcmData.Length;

            if (i == 0)
            {
                result.SampleRate = chunkResult.SampleRate;
                result.BitsPerSample = chunkResult.BitsPerSample;
                result.Channels = chunkResult.Channels;
            }

            result.PcmData = Concatenate(result.PcmData, chunkResult.PcmData);
        }

        _logger.LogInformation("TTS: concatenated {ChunkCount} chunks, {TotalBytes} bytes of PCM.", chunks.Count, totalBytes);
        return result;
    }

    async Task<TtsAudioResult> GenerateChunkAsync(string text, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            input = text,
            response_format = "wav"
        });

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("audio/speech", content, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var wavBytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return StripWavHeader(wavBytes);
    }

    static List<string> SplitIntoChunks(string text)
    {
        var chunks = new List<string>();
        var sentences = text.Split(new[] { '.', '!', '?', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();

        foreach (var sentence in sentences)
        {
            var trimmed = sentence.Trim();
            if (trimmed.Length == 0) continue;

            var withPunct = trimmed + ". ";
            if (current.Length > 0 && current.Length + withPunct.Length > MaxChunkChars)
            {
                if (current.Length > 0)
                    chunks.Add(current.ToString().Trim());
                current.Clear();
            }

            current.Append(withPunct);

            if (current.Length >= MaxChunkChars)
            {
                chunks.Add(current.ToString().Trim());
                current.Clear();
            }
        }

        if (current.Length > 0)
            chunks.Add(current.ToString().Trim());

        if (chunks.Count == 0)
            chunks.Add(text[..Math.Min(text.Length, MaxChunkChars)]);

        return chunks;
    }

    static byte[] Concatenate(byte[] a, byte[] b)
    {
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;

        var result = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, result, 0, a.Length);
        Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
        return result;
    }

    TtsAudioResult StripWavHeader(byte[] wavBytes)
    {
        var result = new TtsAudioResult();

        if (wavBytes.Length < 44)
            throw new InvalidOperationException("WAV file too small to contain valid header.");

        if (BitConverter.ToString(wavBytes, 0, 4) != "52-49-46-46")
            throw new InvalidOperationException("Invalid WAV file: missing RIFF header.");

        int sampleRate = 0, channels = 1, bitsPerSample = 16;

        for (int pos = 12; pos < wavBytes.Length - 7; pos++)
        {
            if (BitConverter.ToString(wavBytes, pos, 4) == "66-6D-74-20")
            {
                int chunkSize = BitConverter.ToInt32(wavBytes, pos + 4);
                if (chunkSize >= 16)
                {
                    int audioFormat = BitConverter.ToInt16(wavBytes, pos + 8);
                    channels = BitConverter.ToInt16(wavBytes, pos + 10);
                    sampleRate = BitConverter.ToInt32(wavBytes, pos + 12);
                    bitsPerSample = BitConverter.ToInt16(wavBytes, pos + 22);
                }
                break;
            }
        }

        int dataPos = FindDataChunk(wavBytes);
        if (dataPos == -1)
            throw new InvalidOperationException("WAV file missing 'data' chunk.");

        int dataChunkStart = dataPos + 8;
        int dataLength = wavBytes.Length - dataChunkStart;
        result.PcmData = wavBytes[dataChunkStart..];
        result.SampleRate = sampleRate;
        result.BitsPerSample = bitsPerSample;
        result.Channels = channels;

        _logger.LogDebug("TTS: WAV parsed — {SampleRate}Hz, {Bits}bit, {Channels}ch, {DataLen} bytes PCM.",
            sampleRate, bitsPerSample, channels, dataLength);

        return result;
    }

    static int FindDataChunk(byte[] wavBytes)
    {
        for (int pos = 12; pos < wavBytes.Length - 7; pos++)
        {
            if (BitConverter.ToString(wavBytes, pos, 4) == "64-61-74-61")
                return pos;
        }
        return -1;
    }
}
