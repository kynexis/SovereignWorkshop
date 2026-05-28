using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Api.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Weaver
{
    public class BatchProcessorTests
    {
        private static readonly string SmallVolume = string.Join("\n", new[]
        {
            JsonSerializer.Serialize(new
                { SemanticRole = "user", Contents = new[] { new { Text = "First paragraph." } } }),
            JsonSerializer.Serialize(new
                { SemanticRole = "user", Contents = new[] { new { Text = "Second paragraph." } } }),
            JsonSerializer.Serialize(new
                { SemanticRole = "user", Contents = new[] { new { Text = "Third paragraph." } } })
        });

        [Fact]
        public void SplitLongParagraph_SplitsCorrectly()
        {
            var charBudget = 10; // Use a small budget for testing purposes

            // Test 1: Paragraph with spaces, splits at whitespace
            var paragraph1 = "This is a long sentence that needs to be split into multiple pieces.";
            var expected1 = new List<string>
            {
                "This is a",
                "long",
                "sentence",
                "that",
                "needs to",
                "be split",
                "into",
                "multiple",
                "pieces."
            };
            var result1 = BatchProcessor.SplitLongParagraph(paragraph1, charBudget);
            Assert.Equal(expected1, result1);

            // Test 2: Paragraph without spaces, forces splits
            var paragraph2 = "abcdefghijklmnopqrstuvwxyz";
            var expected2 = new List<string>
            {
                "abcdefghij",
                "klmnopqrst",
                "uvwxyz"
            };
            var result2 = BatchProcessor.SplitLongParagraph(paragraph2, charBudget);
            Assert.Equal(expected2, result2);

            // Test 3: Paragraph with mixed spaces and long words
            var paragraph3 = "Thisisalongwordand then anotherverylongwordhere.";
            var expected3 = new List<string>
            {
                "Thisisalon",
                "gwordand",
                "then",
                "anotherver",
                "ylongwordh",
                "ere."
            };
            var result3 = BatchProcessor.SplitLongParagraph(paragraph3, charBudget);
            Assert.Equal(expected3, result3);

            // Test 4: Paragraph shorter than budget
            var paragraph4 = "Short text";
            var expected4 = new List<string> { "Short text" };
            var result4 = BatchProcessor.SplitLongParagraph(paragraph4, charBudget);
            Assert.Equal(expected4, result4);

            // Test 5: Empty paragraph
            var paragraph5 = "";
            var expected5 = new List<string>();
            var result5 = BatchProcessor.SplitLongParagraph(paragraph5, charBudget);
            Assert.Equal(expected5, result5);

            // Test 6: Paragraph with only whitespace
            var paragraph6 = "   \n \t  ";
            var expected6 = new List<string>();
            var result6 = BatchProcessor.SplitLongParagraph(paragraph6, charBudget);
            Assert.Equal(expected6, result6);

            // Test 7: Paragraph where a piece ends exactly on charBudget (no trailing space removal)
            var paragraph7 = "1234567890ABCDEFGHIJ"; // 10, 10
            var expected7 = new List<string> { "1234567890", "ABCDEFGHIJ" };
            var result7 = BatchProcessor.SplitLongParagraph(paragraph7, charBudget);
            Assert.Equal(expected7, result7);

            // Test 8: Multiple whitespace characters
            var paragraph8 = "word1    word2";
            var expected8 = new List<string> { "word1", "word2" };
            var result8 = BatchProcessor.SplitLongParagraph(paragraph8, charBudget);
            Assert.Equal(expected8, result8);

            // Test 9: Whitespace at the beginning and end of a piece
            var paragraph9 = "   leading   text   trailing   ";
            var expected9 = new List<string> { "leading", "text", "trailing" };
            var result9 = BatchProcessor.SplitLongParagraph(paragraph9, charBudget);
            Assert.Equal(expected9, result9);
        }

        [Fact]
        public async Task ProcessSmallVolume_ProducesExpectedChunksAndCallsLibrarian()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            (string? summary, int? tokens) summaryResult = ("canonical summary", 100);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(
                    It.IsAny<IReadOnlyList<ServerMessage>>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(summaryResult);

            var librarianMock = SharedMocks.CreateLibrarianClientMock(mock =>
            {
                mock.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.Accepted));
            });

            var loggerMock = new Mock<ILogger<BatchProcessor>>();
            var slotQueueMock = new Mock<ISlotQueueManager>();
            // EnqueueScopedAsync will be awaited by the BatchProcessor; set up a simple successful completion.
            slotQueueMock.Setup(q => q.EnqueueScopedAsync(
                    It.IsAny<int>(),
                    It.IsAny<Func<IServiceProvider, CancellationToken, Task>>(),
                    It.IsAny<SlotQueuePriority>(),
                    It.IsAny<CancellationToken>()))
                .Returns<int, Func<IServiceProvider, CancellationToken, Task>, SlotQueuePriority,
                    CancellationToken>(async (slot, work, pri, ct) =>
                {
                    // Create a fake IServiceProvider that returns the mocks when GetRequiredService<T>() is called.
                    var spMock = new Mock<IServiceProvider>();
                    spMock.Setup(sp => sp.GetService(typeof(ISummarizer))).Returns(summarizerMock.Object);
                    spMock.Setup(sp => sp.GetService(typeof(ILibrarianClient))).Returns(librarianMock.Object);
                    // Some code paths may call GetRequiredService<T>() extension; provide required behavior via GetService above.
                    await work(spMock.Object, ct).ConfigureAwait(false);
                });


            var processor = new BatchProcessor(summarizerMock.Object, librarianMock.Object, loggerMock.Object,
                slotQueueMock.Object);

            // Act
            var result = await processor.StartMigrationAsync(SmallVolume, collectionNameHint: "test-collection",
                ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal("Succeeded", result.State);
            Assert.Equal(100, result.PercentComplete);
            librarianMock.Verify(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            summarizerMock.Verify(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(),
                It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Fact]
        public async Task SummarizerReturnsEmpty_SkipsIntakeButCompletes()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            (string? summary, int? tokens) emptyResult = (null, null);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(
                    It.IsAny<IReadOnlyList<ServerMessage>>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(emptyResult);

            var llmClientMock = SharedMocks.CreateLlmClientMock();
            var librarianMock = SharedMocks.CreateLibrarianClientMock(mock =>
            {
                mock.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
                    .Throws(new InvalidOperationException(
                        "Intake should not be called when summarizer returns empty."));
            });

            var loggerMock = new Mock<ILogger<BatchProcessor>>();
            var slotQueueMock = new Mock<ISlotQueueManager>();
            slotQueueMock.Setup(q => q.EnqueueScopedAsync(
                    It.IsAny<int>(),
                    It.IsAny<Func<IServiceProvider, CancellationToken, Task>>(),
                    It.IsAny<SlotQueuePriority>(),
                    It.IsAny<CancellationToken>()))
                .Returns<int, Func<IServiceProvider, CancellationToken, Task>, SlotQueuePriority,
                    CancellationToken>(async (slot, work, pri, ct) =>
                {
                    // Provide a fake IServiceProvider so the queued delegate can resolve scoped services.
                    var spMock = new Mock<IServiceProvider>();
                    spMock.Setup(sp => sp.GetService(typeof(ISummarizer))).Returns(summarizerMock.Object);
                    spMock.Setup(sp => sp.GetService(typeof(ILibrarianClient))).Returns(librarianMock.Object);
                    // Execute the queued work with the fake provider
                    await work(spMock.Object, ct).ConfigureAwait(false);
                });

            var processor = new BatchProcessor(summarizerMock.Object, librarianMock.Object, loggerMock.Object,
                slotQueueMock.Object);

            // Act
            var result =
                await processor.StartMigrationAsync(SmallVolume, collectionNameHint: null, ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal("Succeeded", result.State);
            Assert.Equal(100, result.PercentComplete);
            summarizerMock.Verify(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(),
                It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            librarianMock.Verify(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public void ParseJsonlMessages_HandlesMalformedLines()
        {
            // Arrange
            var jsonlContent = string.Join("\n", new[]
            {
                JsonSerializer.Serialize(new
                    { SemanticRole = "user", Contents = new[] { new { Text = "Valid message 1." } } }),
                "this is not json", // Malformed line
                JsonSerializer.Serialize(new
                {
                    semanticRole = "assistant",
                    Contents = new[] { new { Text = "Valid message 2 with different casing." } }
                }),
                "{ \"SemanticRole\": \"system\", \"Contents\": [ { \"Text\": \"Valid message 3.\" } }", // Malformed JSON, missing bracket
                JsonSerializer.Serialize(new
                {
                    SemanticRole = "user", Contents = new[] { new { Text = "" } }
                }), // Valid JSON, but empty text content
                JsonSerializer.Serialize(new
                {
                    SemanticRole = "user", Text = "Valid message 4 with top-level text."
                }), // Older format with top-level Text
                "   ", // Empty line with whitespace
                JsonSerializer.Serialize(new
                {
                    SemanticRole = "user", Contents = new object[] { new { AttachmentId = "123" } }
                }) // Valid JSON, but no text content
            });

            // Act
            var result = BatchProcessor.ParseJsonlMessages(jsonlContent);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(3, result.Count); // Expecting 3 valid messages to be parsed

            Assert.Equal("user", result[0].SemanticRole);
            Assert.Equal("Valid message 1.", result[0].Contents.First().Text);

            Assert.Equal("assistant", result[1].SemanticRole);
            Assert.Equal("Valid message 2 with different casing.", result[1].Contents.First().Text);

            Assert.Equal("user", result[2].SemanticRole);
            Assert.Equal("Valid message 4 with top-level text.", result[2].Contents.First().Text);
            Assert.Equal("user", result[2].SemanticRole);
            Assert.Equal("Valid message 4 with top-level text.", result[2].Contents.First().Text);
        }
    }
}