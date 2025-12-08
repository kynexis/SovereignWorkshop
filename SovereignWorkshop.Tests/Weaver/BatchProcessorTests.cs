using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Weaver
{
    public class BatchProcessorTests
    {
        private static readonly string SmallVolume = string.Join("\n", new[]
        {
            JsonSerializer.Serialize(new { SemanticRole = "user", Contents = new[] { new { Text = "First paragraph." } } }),
            JsonSerializer.Serialize(new { SemanticRole = "user", Contents = new[] { new { Text = "Second paragraph." } } }),
            JsonSerializer.Serialize(new { SemanticRole = "user", Contents = new[] { new { Text = "Third paragraph." } } })
        });

        [Fact]
        public async Task ProcessSmallVolume_ProducesExpectedChunksAndCallsLibrarian()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            (string? summary, int? tokens) summaryResult = ("canonical summary", 100);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(summaryResult);

            var llmClientMock = SharedMocks.CreateLlmClientMock();
            var librarianMock = SharedMocks.CreateLibrarianClientMock(mock =>
            {
                mock.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.Accepted));
            });

            var loggerMock = new Mock<ILogger<BatchProcessor>>();
            var processor = new BatchProcessor(summarizerMock.Object, llmClientMock.Object, librarianMock.Object, loggerMock.Object);

            // Act
            var result = await processor.StartMigrationAsync(SmallVolume, collectionNameHint: "test-collection", ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal("Succeeded", result.State);
            Assert.Equal(100, result.PercentComplete);
            librarianMock.Verify(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            summarizerMock.Verify(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Fact]
        public async Task SummarizerReturnsEmpty_SkipsIntakeButCompletes()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            (string? summary, int? tokens) emptyResult = (null, null);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(emptyResult);

            var llmClientMock = SharedMocks.CreateLlmClientMock();
            var librarianMock = SharedMocks.CreateLibrarianClientMock(mock =>
            {
                mock.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
                    .Throws(new InvalidOperationException("Intake should not be called when summarizer returns empty."));
            });
            
            var loggerMock = new Mock<ILogger<BatchProcessor>>();
            var processor = new BatchProcessor(summarizerMock.Object, llmClientMock.Object, librarianMock.Object, loggerMock.Object);

            // Act
            var result = await processor.StartMigrationAsync(SmallVolume, collectionNameHint: null, ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal("Succeeded", result.State);
            Assert.Equal(100, result.PercentComplete);
            summarizerMock.Verify(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            librarianMock.Verify(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}