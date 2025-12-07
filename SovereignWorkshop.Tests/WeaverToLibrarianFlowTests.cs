using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshop.Weaver.Services;
using Xunit;

namespace SovereignWorkshop.Tests
{
    public class WeaverToLibrarianFlowTests
    {
        // A short Genesis JSON the summarizer will "produce"
        private const string GenesisJson =
            "{\"bookTitle\":\"AutoBook\",\"bookPreamble\":\"p\",\"parts\":[{\"partTitle\":\"P\",\"partPreamble\":\"pp\",\"sections\":[{\"title\":\"S\",\"artifact\":\"A\",\"revelation\":\"R\"}]}]}";

        private static Mock<IBackgroundTaskQueue> CreateImmediateBgQueueMock()
        {
            var bgMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Strict);

            // EnqueueScopedAsync(Func<IServiceProvider, CancellationToken, Task> work)
            bgMock
                .Setup(q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()))
                .Returns<Func<IServiceProvider, CancellationToken, Task>>(work =>
                {
                    // Execute in background (fire-and-forget) so the test can continue.
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            // Use a minimal IServiceProvider mock for the scoped work.
                            await work(Mock.Of<IServiceProvider>(), CancellationToken.None);
                        }
                        catch
                        {
                            // swallow exceptions here; tests will assert expectations separately
                        }
                    });

                    return Task.CompletedTask;
                });

            // EnqueueAsync(Func<CancellationToken, Task> work)
            bgMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Returns<Func<CancellationToken, Task>>(work =>
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await work(CancellationToken.None);
                        }
                        catch
                        {
                        }
                    });

                    return Task.CompletedTask;
                });

            // Minimal no-op implementations for other interface members used by production code (if any).
            bgMock.Setup(q => q.ReportError(It.IsAny<Exception>())).Verifiable();
            bgMock.Setup(q => q.GetQueuedCount()).Returns(0);
            bgMock.Setup(q => q.GetRecentErrors()).Returns(Array.Empty<string>());
            bgMock.Setup(q => q.ClearRecentErrors()).Verifiable();
            bgMock.Setup(q => q.WaitForEmptyAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            bgMock.Setup(q => q.DequeueAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync((Func<CancellationToken, Task>?)null);

            return bgMock;
        }

        [Fact]
        public async Task ContextWeaver_SummarizerOutput_IsSentToLibrarianIntake()
        {
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            // When called, return (summaryText, tokenCount)
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(It.IsAny<IReadOnlyList<ServerMessage>>(), It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((GenesisJson, 10000));

            var logger = new NullLogger<ContextWeaver>();

            // Background queue mock that executes enqueued delegates immediately (in background)
            var bgMock = CreateImmediateBgQueueMock();
            var bgQueue = bgMock.Object;

            // Mock ILLMClient (not used by ContextWeaver here as we stubbed ISummarizer)
            var llmClientMock = new Mock<ILLMClient>(MockBehavior.Loose);

            // Create a mock ILibrarianClient to verify IntakeAsync is called with the Genesis JSON
            var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Strict);
            librarianMock
                .Setup(c => c.IntakeAsync(It.Is<IntakeRequest>(r =>
                        r != null &&
                        !string.IsNullOrWhiteSpace(r.SummaryCandidate) &&
                        r.SummaryCandidate.Contains("\"bookTitle\":\"AutoBook\"")),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Accepted))
                .Verifiable();

            // Mock IContextSynthesizer (not exercised in this test)
            var synthMock = new Mock<IContextSynthesizer>(MockBehavior.Loose);

            // Provide configuration where Librarian:UseExternalLibrarian = true
            var inMemory = new Dictionary<string, string?> { { "Librarian:UseExternalLibrarian", "true" } };
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(inMemory).Build();

            // Build the ContextWeaver with mocks
            var weaver = new ContextWeaver(
                summarizerMock.Object,
                logger,
                bgQueue,
                llmClientMock.Object,
                synthMock.Object,
                cfg,
                librarianMock.Object);

            // Create a small conversation (messages)
            var messages = new List<ServerMessage>
            {
                new ServerMessage
                {
                    Id = Guid.NewGuid(), SemanticRole = "user",
                    Contents = new List<ServerMessageContentPart> { new("hello") }
                },
                new ServerMessage
                {
                    Id = Guid.NewGuid(), SemanticRole = "assistant",
                    Contents = new List<ServerMessageContentPart> { new("hi") }
                }
            };

            // Act: trigger the weave. Provide an onArchived callback that will be invoked after weaver completes.
            var archivedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            await weaver.TriggerWeaveInBackgroundAsync(messages, "conv-1",
                (archived, summary, archivedTokens) =>
                {
                    try
                    {
                        Assert.NotNull(summary);
                        Assert.Contains("\"bookTitle\"", summary);
                        Assert.NotNull(archived);
                        archivedTcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        archivedTcs.TrySetException(ex);
                    }

                    return Task.CompletedTask;
                },
                cancellationToken: CancellationToken.None);

            // Wait for completion (with timeout)
            var completed = await Task.WhenAny(archivedTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.True(completed == archivedTcs.Task, "Weaver callback did not complete in time.");

            // Verify ILibrarianClient.IntakeAsync was called with Genesis JSON
            librarianMock.Verify();

            // Verify summarizer was used
            summarizerMock.Verify();
        }
    }
}