using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Weaver;
using SovereignWorkshop.Weaver.Services;

namespace SovereignWorkshop.Tests
{
    public class BatchProcessorTests
    {
        // Simple multi-paragraph sample volume that should produce multiple chunks under default 25k-token heuristic.
        private const string SmallVolume = @"
First paragraph of a small test volume.
It has a couple of sentences to make it realistic.

Second paragraph introduces another idea and a bit more text.

Third paragraph is short.

Fourth paragraph includes some JSON-like line:
{ ""event"": ""test"", ""value"": 123 }

Fifth paragraph closes the volume with a final remark.
";

        [Fact]
        public async Task ProcessSmallVolume_ProducesExpectedChunksAndCallsLibrarian()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            // Return a deterministic summary for any input
            (string? summary, int? tokens) summaryResult = ("canonical summary", 100);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(summaryResult);

            var llmClientMock = new Mock<ILLMClient>(MockBehavior.Loose);

            var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Strict);
            // Return success HttpResponseMessage for each intake call
            var successResponse = new HttpResponseMessage(HttpStatusCode.Accepted) { ReasonPhrase = "Accepted" };
            librarianMock
                .Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(successResponse);

            var loggerMock = new Mock<ILogger<BatchProcessor>>();
            var processor = new BatchProcessor(summarizerMock.Object, llmClientMock.Object, librarianMock.Object, loggerMock.Object);

            // Act
            var result = await processor.StartMigrationAsync(SmallVolume, collectionNameHint: "test-collection", ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal("Succeeded", result.State);
            Assert.Equal(100, result.PercentComplete);

            // Ensure LunchProcessor called Librarian.IntakeAsync at least once (exact count depends on chunking)
            librarianMock.Verify(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            summarizerMock.Verify(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Fact]
        public async Task SummarizerReturnsEmpty_SkipsIntakeButCompletes()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            // Return null summary to simulate summarizer failing/returning empty
            (string? summary, int? tokens) emptyResult = (null, null);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(emptyResult);

            var llmClientMock = new Mock<ILLMClient>(MockBehavior.Loose);

            var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Strict);
            // We expect IntakeAsync NOT to be called
            librarianMock
                .Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
                .Throws(new InvalidOperationException("Intake should not be called when summarizer returns empty."));

            var loggerMock = new Mock<ILogger<BatchProcessor>>();
            var processor = new BatchProcessor(summarizerMock.Object, llmClientMock.Object, librarianMock.Object, loggerMock.Object);

            // Act
            var result = await processor.StartMigrationAsync(SmallVolume, collectionNameHint: null, ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal("Succeeded", result.State);
            Assert.Equal(100, result.PercentComplete);

            // Verify summarizer was called and IntakeAsync was never called
            summarizerMock.Verify(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            librarianMock.Verify(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}