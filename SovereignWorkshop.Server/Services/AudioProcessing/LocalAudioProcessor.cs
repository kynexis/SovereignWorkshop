using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Wave;
using NLayer.NAudioSupport; // Required for managed MP3 decoding
using SovereignWorkshop.Server.Services.AudioProcessing.Dtos;

namespace SovereignWorkshop.Server.Services.AudioProcessing
{
    public class LocalAudioProcessor
    {
        private const double SilenceThresholdDb = -45.0; // Level below which we flag silence
        private const double LoudThresholdDb = -12.0; // Level above which we flag agitation/loudness
        public const int FrameSizeMs = 100; // 100ms analysis window

        /// <summary>
        /// Analyzes wave properties. Handles WAV, MP3, and OGG cross-platform.
        /// </summary>
        public async Task<AudioChannelTracks> ProcessAudioTracksAsync(string inputWavPath, string outputDirectory)
        {
            if (!File.Exists(inputWavPath))
                throw new FileNotFoundException("Source call recording not found.", inputWavPath);

            Directory.CreateDirectory(outputDirectory);

            WaveStream reader;
            try
            {
                // 1. Try reading as WAV first.
                // WaveFileReader is pure managed C# and runs on Linux without calling native Windows APIs.
                reader = new WaveFileReader(inputWavPath);
            }
            catch (FormatException)
            {
                // 2. If it is not a valid WAV (e.g., an MP3 file mislabeled with a .wav extension),
                // fall back to reading as MP3 using the fully managed NLayer decoder.
                try
                {
                    var builder = new Mp3FileReaderBase.FrameDecompressorBuilder(wf => new Mp3FrameDecompressor(wf));
                    reader = new Mp3FileReaderBase(inputWavPath, builder);
                }
                catch (Exception)
                {
                    // 3. Fall back to OGG format if NAudio.Vorbis is installed
                    try
                    {
                        reader = new NAudio.Vorbis.VorbisWaveReader(inputWavPath);
                    }
                    catch (Exception finalEx)
                    {
                        throw new NotSupportedException(
                            $"Unsupported format or corrupted file: '{Path.GetFileName(inputWavPath)}'. " +
                            "On Linux, only WAV, MP3, and OGG formats are supported natively with managed decoders.", finalEx);
                    }
                }
            }

            using (reader)
            {
                var format = reader.WaveFormat;
                var sampleProvider = reader.ToSampleProvider();

                if (format.Channels == 1)
                {
                    // Single channel: Resample to 16kHz for Whisper compatibility
                    string outputPath = Path.Combine(outputDirectory,
                        $"{Path.GetFileNameWithoutExtension(inputWavPath)}_Resampled.wav");

                    // Calculate total samples based on duration
                    int totalSamples = (int)(reader.TotalTime.TotalSeconds * format.SampleRate);
                    float[] buffer = new float[totalSamples];
                    int read = sampleProvider.Read(buffer, 0, buffer.Length);
                    var samples = buffer.Take(read).ToList();

                    SaveResampledTrack(samples, format.SampleRate, outputPath);

                    var singleChannelEvents = AnalyzeMonoChannel(samples, format.SampleRate, "Combined");
                    return new AudioChannelTracks(outputPath, null, false, singleChannelEvents);
                }

                if (format.Channels == 2)
                {
                    string agentPath = Path.Combine(outputDirectory,
                        $"{Path.GetFileNameWithoutExtension(inputWavPath)}_Agent.wav");
                    string customerPath = Path.Combine(outputDirectory,
                        $"{Path.GetFileNameWithoutExtension(inputWavPath)}_Customer.wav");

                    var splitEvents = await SplitStereoAndAnalyzeAsync(reader, agentPath, customerPath);
                    return new AudioChannelTracks(agentPath, customerPath, true, splitEvents);
                }

                throw new NotSupportedException($"Unsupported channel count: {format.Channels}");
            }
        }

        private async Task<List<AudioMetadata>> SplitStereoAndAnalyzeAsync(
            WaveStream reader, string agentPath, string customerPath)
        {
            var format = reader.WaveFormat;
            var sampleProvider = reader.ToSampleProvider();

            float[] buffer = new float[(int)(format.SampleRate * format.Channels * (FrameSizeMs / 1000.0))];

            var acousticEvents = new List<AudioMetadata>();
            var allAgentSamples = new List<float>();
            var allCustomerSamples = new List<float>();

            double currentTime = 0.0;
            int samplesRead;

            while ((samplesRead = sampleProvider.Read(buffer, 0, buffer.Length)) > 0)
            {
                var agentSamples = new List<float>();
                var customerSamples = new List<float>();

                for (int i = 0; i < samplesRead; i += format.Channels)
                {
                    agentSamples.Add(buffer[i]);
                    if (format.Channels > 1 && i + 1 < samplesRead)
                    {
                        customerSamples.Add(buffer[i + 1]);
                    }
                }

                allAgentSamples.AddRange(agentSamples);
                allCustomerSamples.AddRange(customerSamples);

                double duration = (double)agentSamples.Count / format.SampleRate;
                double endTime = currentTime + duration;

                ProcessChannelFrameMetrics(agentSamples, "Agent", currentTime, endTime, acousticEvents);
                ProcessChannelFrameMetrics(customerSamples, "Customer", currentTime, endTime, acousticEvents);

                currentTime = endTime;
            }

            // Use the helper to resample and save
            SaveResampledTrack(allAgentSamples, format.SampleRate, agentPath);
            SaveResampledTrack(allCustomerSamples, format.SampleRate, customerPath);

            return acousticEvents;
        }

        private List<AudioMetadata> AnalyzeMonoChannel(List<float> allSamples, int sampleRate, string role)
        {
            int samplesPerFrame = (int)(sampleRate * (FrameSizeMs / 1000.0));
            var events = new List<AudioMetadata>();
            double currentTime = 0.0;

            for (int i = 0; i < allSamples.Count; i += samplesPerFrame)
            {
                var samples = allSamples.Skip(i).Take(samplesPerFrame).ToList();
                double duration = (double)samples.Count / sampleRate;
                double endTime = currentTime + duration;

                ProcessChannelFrameMetrics(samples, role, currentTime, endTime, events);
                currentTime = endTime;
            }

            return events;
        }

        // Simple, highly robust NAudio 16kHz resampling helper
        private void SaveResampledTrack(List<float> samples, int sourceSampleRate, string outputPath)
        {
            var targetFormat = new WaveFormat(16000, 16, 1);

            // 1. Create a provider for our split floating point PCM samples (using the custom nested class)
            var rawProvider = new ListSampleProvider(samples, sourceSampleRate);

            // 2. Resample the audio stream from the call source rate to exactly 16kHz
            var resampler = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(rawProvider, 16000);

            // 3. Write it out cleanly as a 16-bit PCM mono file
            using var writer = new WaveFileWriter(outputPath, targetFormat);
            var buffer = new float[16000];
            int read;
            while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
            {
                // Convert floating samples back to 16-bit PCM array
                var bytes = ToByteArray(buffer.Take(read).ToList(), 16);
                writer.Write(bytes, 0, bytes.Length);
            }
        }

        private void ProcessChannelFrameMetrics(
            List<float> samples, string role, double start, double end, List<AudioMetadata> events)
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
                Role: role,
                StartTime: start,
                EndTime: end,
                AverageDecibels: Math.Round(db, 2),
                PeakDecibels: Math.Round(peakDb, 2),
                IsLoud: db > LoudThresholdDb,
                IsSilent: db < SilenceThresholdDb
            ));
        }

        private byte[] ToByteArray(List<float> samples, int bitsPerSample)
        {
            if (bitsPerSample == 16)
            {
                byte[] byteArray = new byte[samples.Count * 2];
                for (int i = 0; i < samples.Count; i++)
                {
                    // Clamp and scale to signed 16-bit short boundaries
                    short val = (short)Math.Clamp(samples[i] * short.MaxValue, short.MinValue, short.MaxValue);
                    BitConverter.TryWriteBytes(byteArray.AsSpan(i * 2), val);
                }

                return byteArray;
            }
            else if (bitsPerSample == 32)
            {
                byte[] byteArray = new byte[samples.Count * 4];
                for (int i = 0; i < samples.Count; i++)
                {
                    float val = samples[i];
                    BitConverter.TryWriteBytes(byteArray.AsSpan(i * 4), val);
                }

                return byteArray;
            }

            throw new NotSupportedException(
                $"Only 16-bit and 32-bit PCM exports supported. Target bit depth was: {bitsPerSample}");
        }

        /// <summary>
        /// Nested private class that bridges our raw floating-point samples to 
        /// NAudio's stream-based ISampleProvider architecture.
        /// </summary>
        private class ListSampleProvider : ISampleProvider
        {
            private readonly List<float> _samples;
            private int _position = 0;

            public ListSampleProvider(List<float> samples, int sampleRate)
            {
                _samples = samples ?? throw new ArgumentNullException(nameof(samples));
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
            }

            public WaveFormat WaveFormat { get; }

            public int Read(float[] buffer, int offset, int count)
            {
                int available = _samples.Count - _position;
                if (available <= 0) return 0;

                int samplesToCopy = Math.Min(count, available);
                _samples.CopyTo(_position, buffer, offset, samplesToCopy);
                _position += samplesToCopy;
                return samplesToCopy;
            }
        }
    }
}