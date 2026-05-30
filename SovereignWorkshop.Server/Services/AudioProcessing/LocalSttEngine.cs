using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using SovereignWorkshop.Server.Services.AudioProcessing.Dtos;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace SovereignWorkshop.Server.Services.AudioProcessing
{
    public class LocalSttEngine
    {
        private readonly string _modelPath;
        private readonly GgmlType _modelType = GgmlType.Small;
        private readonly WhisperFactoryOptions _factoryOptions;

        public LocalSttEngine(string? customModelPath = null)
        {
            _modelPath = customModelPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ggml-small.en.bin");

            // --- GPU / CPU CONFIGURATION ---

            // OPTION A: Force CPU-only fallback
            // RuntimeOptions.RuntimeLibraryOrder = new List<RuntimeLibrary> { RuntimeLibrary.Cpu };
            // _factoryOptions = new WhisperFactoryOptions { UseGpu = false };

            // OPTION B: Target the second GPU (Device 1) to avoid resource locks on GPU 0
            _factoryOptions = new WhisperFactoryOptions 
            { 
                GpuDevice = 1, 
                UseGpu = true 
            };
        }

        public async Task<List<TranscriptionSegment>> TranscribeTrackAsync(string audioPath, string speaker)
        {
            if (!File.Exists(audioPath))
                throw new FileNotFoundException("Cannot transcribe missing audio file.", audioPath);

            // Ensure local model exists
            if (!File.Exists(_modelPath))
            {
                Console.WriteLine($"[Whisper] Model not found locally. Downloading {_modelType} model from Hugging Face...");
                using var modelStream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(_modelType);
                
                using var fileWriter = new FileStream(_modelPath, FileMode.Create, FileAccess.Write);
                await modelStream.CopyToAsync(fileWriter);
                Console.WriteLine($"[Whisper] Model downloaded successfully to {_modelPath}");
            }

            var segments = new List<TranscriptionSegment>();

            // Initialize Whisper factory with our options
            using var whisperFactory = WhisperFactory.FromPath(_modelPath, _factoryOptions);
            
            using var processor = whisperFactory.CreateBuilder()
                .WithLanguage("en")
                .Build();

            using var fileStream = File.OpenRead(audioPath);
            
            await foreach (var result in processor.ProcessAsync(fileStream))
            {
                segments.Add(new TranscriptionSegment(
                    Speaker: speaker,
                    StartTime: result.Start.TotalSeconds,
                    EndTime: result.End.TotalSeconds,
                    Text: result.Text.Trim()
                ));
            }

            return segments;
        }
    }
}