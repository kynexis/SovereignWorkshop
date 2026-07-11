using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Weaver.Api.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Chat
{
    public class WeaverSummarizerTests : IDisposable
    {
        private readonly Mock<ILLMClient> _mockLlmClient;
        private readonly Mock<ILogger<WeaverSummarizer>> _mockLogger;
        private readonly Mock<ISlotQueueManager> _slotQueueMock;
        private readonly IConfiguration _defaultConfiguration;
        private readonly WeaverSummarizer _defaultSummarizer;
        private readonly string _tempFilePath;
        private readonly string _tempGrammarPath;

        public WeaverSummarizerTests()
        {
            _mockLlmClient = new Mock<ILLMClient>();
            _mockLogger = new Mock<ILogger<WeaverSummarizer>>();
            _slotQueueMock = new Mock<ISlotQueueManager>();

            _slotQueueMock
                .Setup(q => q.EnqueueScopedAsync(It.IsAny<int>(),
                    It.IsAny<Func<IServiceProvider, CancellationToken, Task>>(), It.IsAny<SlotQueuePriority>(),
                    It.IsAny<CancellationToken>()))
                .Returns<int, Func<IServiceProvider, CancellationToken, Task>, SlotQueuePriority,
                    CancellationToken>(async (slot, work, pri, ct) => { await work(null!, ct).ConfigureAwait(false); });
            
            var inMemorySettings = new Dictionary<string, string?>
            {
                {"Weaver:DefaultTemperature", "0.6"},
                {"Weaver:DefaultTopP", "0.9"},
                {"Weaver:DefaultMaxTokens", "40000"},
                {"Weaver:DefaultTopK", "20"},
                {"Weaver:PromptPath", null},
                {"Weaver:GrammarPath", null}
            };
            _defaultConfiguration = new ConfigurationBuilder()
                .AddInMemoryCollection(inMemorySettings)
                .Build();

            _defaultSummarizer = new WeaverSummarizer(
                _mockLlmClient.Object,
                _slotQueueMock.Object,
                _mockLogger.Object,
                _defaultConfiguration);

            _tempFilePath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _tempGrammarPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        }

        public void Dispose()
        {
            if (File.Exists(_tempFilePath))
                File.Delete(_tempFilePath);
            if (File.Exists(_tempGrammarPath))
                File.Delete(_tempGrammarPath);
            var docsPath = Path.Combine(AppContext.BaseDirectory, "Docs");
            if (Directory.Exists(docsPath))
            {
                Directory.Delete(docsPath, true);
            }
        }

        private WeaverSummarizer CreateSummarizerWithConfig(Dictionary<string, string?> settings)
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build();
            return new WeaverSummarizer(
                _mockLlmClient.Object, 
                _slotQueueMock.Object,
                _mockLogger.Object,
                config);
        }

        // --- Constructor Tests ---

        [Fact]
        public void Constructor_ThrowsArgumentNullException_ForNullLlmClient()
        {
            Assert.Throws<ArgumentNullException>(() => new WeaverSummarizer(
                null, 
                _slotQueueMock.Object,
                _mockLogger.Object,
                _defaultConfiguration));
        }

        [Fact]
        public void Constructor_ThrowsArgumentNullException_ForNullLogger()
        {
            Assert.Throws<ArgumentNullException>(() => new WeaverSummarizer(
                _mockLlmClient.Object, 
                _slotQueueMock.Object,
                null,
                _defaultConfiguration));
        }

        [Fact]
        public void Constructor_ThrowsArgumentNullException_ForNullConfiguration()
        {
            Assert.Throws<ArgumentNullException>(() => new WeaverSummarizer(
                _mockLlmClient.Object,
                _slotQueueMock.Object,
                _mockLogger.Object,
                null));
        }

        // --- CountTokensForMessagesAsync Tests ---

        [Fact]
        public async Task CountTokensForMessagesAsync_ReturnsZeroForNullMessages()
        {
            var result = await _defaultSummarizer.CountTokensForMessagesAsync(null, "convId");
            Assert.Equal(0, result);
        }

        [Fact]
        public async Task CountTokensForMessagesAsync_ReturnsZeroForEmptyMessages()
        {
            var result = await _defaultSummarizer.CountTokensForMessagesAsync(new List<ServerMessage>(), "convId");
            Assert.Equal(0, result);
        }

        [Fact]
        public async Task CountTokensForMessagesAsync_UsesLlmClientWhenAvailable()
        {
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(100);

            var messages = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "hello" } } } };
            var result = await _defaultSummarizer.CountTokensForMessagesAsync(messages, "convId");

            Assert.Equal(100, result);
            _mockLlmClient.Verify(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task CountTokensForMessagesAsync_FallsBackToHeuristic_WhenLlmClientFails()
        {
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Exception("LLM client failed"));

            var messages = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "this is a test message" } } } };
            var result = await _defaultSummarizer.CountTokensForMessagesAsync(messages, "convId");

            Assert.InRange(result, 5, 6);
            _mockLlmClient.Verify(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        
        // --- SummarizeBatchAsync Tests ---

        [Fact]
        public async Task SummarizeBatchAsync_ReturnsNullForNullBatch()
        {
            var (summary, tokens) = await _defaultSummarizer.SummarizeBatchAsync(null, "convId");
            Assert.Null(summary);
            Assert.Null(tokens);
        }

        [Fact]
        public async Task SummarizeBatchAsync_ReturnsNullForEmptyBatch()
        {
            var (summary, tokens) = await _defaultSummarizer.SummarizeBatchAsync(new List<ServerMessage>(), "convId");
            Assert.Null(summary);
            Assert.Null(tokens);
        }

        [Fact]
        public async Task SummarizeBatchAsync_ReturnsNullForBatchWithNoTextContent()
        {
            var batch = new List<ServerMessage>
            {
                new ServerMessage { SemanticRole = "user", Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { AttachmentId = "att1" } } },
                new ServerMessage { SemanticRole = "model", Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "" } } }
            };
            var (summary, tokens) = await _defaultSummarizer.SummarizeBatchAsync(batch, "convId");
            Assert.Null(summary);
            Assert.Null(tokens);
        }

        [Fact]
        public async Task SummarizeBatchAsync_SuccessfulSummarization()
        {
            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "This is a summary." });
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(50);

            var batch = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "message text" } } } };
            var (summary, tokens) = await _defaultSummarizer.SummarizeBatchAsync(batch, "convId");

            Assert.Equal("This is a summary.", summary);
            Assert.Equal(50, tokens);
            _mockLlmClient.Verify(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task SummarizeBatchAsync_UsesConfiguredPromptPath()
        {
            await File.WriteAllTextAsync(_tempFilePath, "Configured prompt content");
            var summarizerWithConfig = CreateSummarizerWithConfig(new Dictionary<string, string?> { { "Weaver:PromptPath", _tempFilePath } });

            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "Summary" });
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(10);

            var batch = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "message text" } } } };
            await summarizerWithConfig.SummarizeBatchAsync(batch, "convId");

#pragma warning disable CS8602
            _mockLlmClient.Verify(x => x.GetResponseAsync(It.Is<LLMRequest>(req =>
                req.History.Any(msg => msg.Role == "system" && msg.Content.ToString().Contains("Configured prompt content") == true)),
                It.IsAny<CancellationToken>()), Times.Once);
#pragma warning restore CS8602
        }
        
        [Fact]
        public async Task SummarizeBatchAsync_FallsBackToDocsPromptPath()
        {
            var docsPath = Path.Combine(AppContext.BaseDirectory, "Docs");
            Directory.CreateDirectory(docsPath);
            var promptFilePath = Path.Combine(docsPath, "WeaverPrompt.md");
            await File.WriteAllTextAsync(promptFilePath, "Docs prompt content");

            var summarizerWithConfig = CreateSummarizerWithConfig(new Dictionary<string, string?>());

            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "Summary" });
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(10);

            var batch = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "message text" } } } };
            await summarizerWithConfig.SummarizeBatchAsync(batch, "convId");

#pragma warning disable CS8602
            _mockLlmClient.Verify(x => x.GetResponseAsync(It.Is<LLMRequest>(req =>
                req.History.Any(msg => msg.Role == "system" && msg.Content.ToString().Contains("Docs prompt content") == true)),
                It.IsAny<CancellationToken>()), Times.Once);
#pragma warning restore CS8602
        }

        [Fact]
        public async Task SummarizeBatchAsync_FallsBackToInlinePrompt_WhenNoFilesFound()
        {
            var summarizerWithConfig = CreateSummarizerWithConfig(new Dictionary<string, string?> { { "Weaver:PromptPath", "nonexistent-path.md" } });

            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "Summary" });
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(10);

            var batch = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "message text" } } } };
            await summarizerWithConfig.SummarizeBatchAsync(batch, "convId");

#pragma warning disable CS8602
            _mockLlmClient.Verify(x => x.GetResponseAsync(It.Is<LLMRequest>(req =>
                req.History.Any(msg => msg.Role == "system" && msg.Content.ToString().Contains("You are The Weaver, the Royal Historian of the Sovereign Workshop.") == true)),
                It.IsAny<CancellationToken>()), Times.Once);
#pragma warning restore CS8602
        }

        [Fact]
        public async Task SummarizeBatchAsync_UsesConfiguredGrammarPath()
        {
            await File.WriteAllTextAsync(_tempGrammarPath, "root ::= \"grammar test\"");
            var summarizerWithConfig = CreateSummarizerWithConfig(new Dictionary<string, string?> { { "Weaver:GrammarPath", _tempGrammarPath } });

            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "Summary" });
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(10);

            var batch = new List<ServerMessage> { new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "message text" } } } };
            await summarizerWithConfig.SummarizeBatchAsync(batch, "convId");

            _mockLlmClient.Verify(x => x.GetResponseAsync(It.Is<LLMRequest>(req => 
                req.ModelSettings != null && req.ModelSettings.Prompt != null && req.ModelSettings.Prompt.Grammar == "root ::= \"grammar test\""), 
                It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task SummarizeBatchAsync_HandlesLlmClientFailure()
        {
            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Exception("LLM client failed"));

            var batch = new List<ServerMessage> { new() { Contents =
                [new ServerMessageContentPart { Text = "message text" }]
            } };
            var (summary, tokens) = await _defaultSummarizer.SummarizeBatchAsync(batch, "convId");

            Assert.Null(summary);
            Assert.Null(tokens);
            _mockLogger.Verify(x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Summarization request failed in WeaverSummarizer.")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()!), Times.Once);
        }
        
        [Fact]
        public async Task SummarizeBatchAsync_HandlesTokenCountingFailureWithinSummarize()
        {
            _mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "Summary" });
            _mockLlmClient.Setup(x => x.CountTokensForMessagesAsync(It.IsAny<IEnumerable<ServerMessage>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Exception("LLM client token counting failed"));

            var batch = new List<ServerMessage> { new() { Contents = new List<ServerMessageContentPart> { new() { Text = "message text" } } } };
            var (summary, tokens) = await _defaultSummarizer.SummarizeBatchAsync(batch, "convId");

            Assert.Equal("Summary", summary);
            Assert.Equal(3, tokens);
        }
    }
}
