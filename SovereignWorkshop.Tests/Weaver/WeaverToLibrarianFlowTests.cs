using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshop.Weaver.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Weaver
{
    public class WeaverToLibrarianFlowTests
    {
        private const string GenesisJson =
            "{\"bookTitle\":\"AutoBook\",\"bookPreamble\":\"p\",\"parts\":[{\"partTitle\":\"P\",\"partPreamble\":\"pp\",\"sections\":[{\"title\":\"S\",\"artifact\":\"A\",\"revelation\":\"R\"}]}]}";
        
        [Fact]
        public async Task ContextWeaver_SummarizerOutput_IsSentToLibrarianIntake()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((GenesisJson, 10000));

            var librarianMock = new Mock<Core.Clients.ILibrarianClient>(MockBehavior.Strict);
            librarianMock
                .Setup(c => c.IntakeAsync(It.Is<IntakeRequest>(r => r.SummaryCandidate != null && r.SummaryCandidate.Contains("\"bookTitle\":\"AutoBook\"")), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Accepted))
                .Verifiable();
            
            var bgQueueMock = SharedMocks.CreateImmediateBackgroundQueueMock();
            var llmClientMock = SharedMocks.CreateLlmClientMock();
            var synthMock = SharedMocks.CreateSynthesizerMock();
            var cfg = SharedMocks.CreateConfiguration(new Dictionary<string, string?> { { "Librarian:UseExternalLibrarian", "true" } });

            var weaver = new ContextWeaver(
                summarizerMock.Object,
                new NullLogger<ContextWeaver>(),
                bgQueueMock.Object,
                llmClientMock.Object,
                synthMock.Object,
                cfg,
                librarianMock.Object);

            var messages = new List<ServerMessage>
            {
                new() { Id = Guid.NewGuid(), SemanticRole = "user", Contents = new List<ServerMessageContentPart> { new("hello") } },
                new() { Id = Guid.NewGuid(), SemanticRole = "assistant", Contents = new List<ServerMessageContentPart> { new("hi") } }
            };

            var archivedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            // Act
            await weaver.TriggerWeaveInBackgroundAsync(messages, "conv-1",
                onArchived: (archived, summary, _) =>
                {
                    try
                    {
                        Assert.NotNull(summary);
                        Assert.Contains("\"bookTitle\"", summary);
                        Assert.NotNull(archived);
                        archivedTcs.TrySetResult(true);
                    }
                    catch (Exception ex) { archivedTcs.TrySetException(ex); }
                    return Task.CompletedTask;
                },
                cancellationToken: CancellationToken.None);

            // Assert
            var completed = await Task.WhenAny(archivedTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.True(completed == archivedTcs.Task, "Weaver callback did not complete in time.");
            
            librarianMock.Verify();
            summarizerMock.Verify();
        }
    }
}