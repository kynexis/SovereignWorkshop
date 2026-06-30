using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Audio;

namespace SovereignWorkshop.Server.Services.AudioProcessing
{
    public class LocalAudioProcessor
    {
        private const double SilenceThresholdDb = -45.0; // Level below which we flag silence
        private const double LoudThresholdDb = -12.0; // Level above which we flag agitation/loudness
        public const int FrameSizeMs = 100; // 100ms analysis window

        /// <summary>
        /// Analyzes wave properties. Handles WAV, MP3, OGG, FLAC, M4A, and more cross-platform via FFmpeg.
        /// </summary>
        public async Task<AudioChannelTracks> ProcessAudioTracksAsync(string inputWavPath, string outputDirectory)
        {
            if (!File.Exists(inputWavPath))
                throw new FileNotFoundException("Source call recording not found.", inputWavPath);

            Directory.CreateDirectory(outputDirectory);

            // 1. Detect channel count using ffprobe
            int channels = await GetChannelCountAsync(inputWavPath);

            if (channels == 1)
            {
                // Single channel: Resample to 16kHz mono 16-bit PCM WAV for Whisper compatibility
                string outputPath = Path.Combine(outputDirectory,
                    $"{Path.GetFileNameWithoutExtension(inputWavPath)}_Resampled.wav");

                await RunFfmpegAsync($"-y -i \"{inputWavPath}\" -ar 16000 -ac 1 -c:a pcm_s16le \"{outputPath}\"");

                // Read resampled audio into float samples in pure C# (skipping the 44-byte header)
                var samples = await LoadWavSamplesAsync(outputPath);

                var singleChannelEvents = AnalyzeMonoChannel(samples, 16000, "Combined");
                return new AudioChannelTracks(outputPath, null, false, singleChannelEvents);
            }
            else if (channels >= 2)
            {
                string channel1Path = Path.Combine(outputDirectory,
                    $"{Path.GetFileNameWithoutExtension(inputWavPath)}_Channel1.wav");
                string channel2Path = Path.Combine(outputDirectory,
                    $"{Path.GetFileNameWithoutExtension(inputWavPath)}_Channel2.wav");

                // Split stereo channels and resample both to Mono 16kHz 16-bit PCM WAV in a single pass
                await RunFfmpegAsync($"-y -i \"{inputWavPath}\" -filter_complex \"[0:a]channelsplit=channel_layout=stereo[left][right]\" -map \"[left]\" -ar 16000 -c:a pcm_s16le \"{channel1Path}\" -map \"[right]\" -ar 16000 -c:a pcm_s16le \"{channel2Path}\"");

                // Read both channels into float samples
                var channel1Samples = await LoadWavSamplesAsync(channel1Path);
                var channel2Samples = await LoadWavSamplesAsync(channel2Path);

                var splitEvents = new List<AudioMetadata>();
                splitEvents.AddRange(AnalyzeMonoChannel(channel1Samples, 16000, "Channel1"));
                splitEvents.AddRange(AnalyzeMonoChannel(channel2Samples, 16000, "Channel2"));

                return new AudioChannelTracks(channel1Path, channel2Path, true, splitEvents);
            }

            throw new NotSupportedException($"Unsupported channel count: {channels}");
        }

        private async Task<int> GetChannelCountAsync(string inputPath)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "ffprobe",
                    Arguments = $"-v error -select_streams a:0 -show_entries stream=channels -of csv=p=0 \"{inputPath}\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var process = Process.Start(startInfo);
                if (process == null) throw new InvalidOperationException("ffprobe could not be started.");
                string output = await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();

                if (int.TryParse(output.Trim(), out int channels))
                {
                    return channels;
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to run ffprobe. Please ensure ffmpeg/ffprobe is installed on your system.", ex);
            }

            return 1; // Default fallback
        }

        private async Task RunFfmpegAsync(string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true // FFmpeg logs output & warnings to stderr
                };
                using var process = Process.Start(startInfo);
                if (process == null) throw new InvalidOperationException("ffmpeg could not be started.");
                
                string errorOutput = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();

                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException($"FFmpeg exited with code {process.ExitCode}. Error details:\n{errorOutput}");
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to run ffmpeg. Please ensure ffmpeg is installed on your system.", ex);
            }
        }

        private async Task<List<float>> LoadWavSamplesAsync(string wavPath)
        {
            using var stream = File.OpenRead(wavPath);
            
            // Standard uncompressed PCM WAV header is 44 bytes
            byte[] header = new byte[44];
            await stream.ReadExactlyAsync(header, 0, 44);

            byte[] dataBuffer = new byte[stream.Length - 44];
            await stream.ReadExactlyAsync(dataBuffer, 0, dataBuffer.Length);

            var samples = new List<float>(dataBuffer.Length / 2);
            for (int i = 0; i < dataBuffer.Length; i += 2)
            {
                short sample = BitConverter.ToInt16(dataBuffer, i);
                samples.Add(sample / 32768.0f); // Normalize signed short bounds to float boundaries [-1.0, 1.0]
            }
            return samples;
        }

        private List<AudioMetadata> AnalyzeMonoChannel(List<float> allSamples, int sampleRate, string channel)
        {
            int samplesPerFrame = (int)(sampleRate * (FrameSizeMs / 1000.0));
            var events = new List<AudioMetadata>();
            double currentTime = 0.0;

            for (int i = 0; i < allSamples.Count; i += samplesPerFrame)
            {
                var samples = allSamples.Skip(i).Take(samplesPerFrame).ToList();
                double duration = (double)samples.Count / sampleRate;
                double endTime = currentTime + duration;

                ProcessChannelFrameMetrics(samples, channel, currentTime, endTime, events);
                currentTime = endTime;
            }

            return events;
        }

        private void ProcessChannelFrameMetrics(
            List<float> samples, string channel, double start, double end, List<AudioMetadata> events)
        {
            if (!samples.Any()) return;

            // Calculate Root Mean Square (RMS)
            double sumOfSquares = samples.Sum(s => s * s);
            double rms = Math.Sqrt(sumOfSquares / samples.Count);

            // Convert to decibels relative to full scale (dBFS) where 0 is maximum digital limit
            double db = rms > 0 ? 20 * Math.Log10(rms) : -100.0;

            // Peak calculation
            float peakSample = samples.Max(Math.Abs);
            double peakDb = peakSample > 0 ? 20 * Math.Log10(peakSample) : -100.0;

            events.Add(new AudioMetadata(
                Channel: channel,
                StartTime: start,
                EndTime: end,
                AverageDecibels: Math.Round(db, 2),
                PeakDecibels: Math.Round(peakDb, 2),
                IsLoud: db > LoudThresholdDb,
                IsSilent: db < SilenceThresholdDb
            ));
        }
    }
}