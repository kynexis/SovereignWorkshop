using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Api.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Weaver
{
    public class ContextSynthesizerTests
    {
        [Fact]
        public async Task ProcessAndInjectContextAsync_WhenLibrarianReturnsChunks_UsesLLMToSynthesizeAndReturnsContent()
        {
            // Arrange
            var smallChunks = new List<string> { "chunk A", "chunk B" };
            var userQuery = "What is important?";
            var currentConversation = new List<ServerMessage>
                { new() { SemanticRole = "user", Contents = new List<ServerMessageContentPart> { new("hi") } } };
            
            var expectedSynth = "SYNTHESIZED CONTEXT BLOCK";
            var llmMock = SharedMocks.CreateLlmClientMock(mock =>
            {
                mock.Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new LLMResponse { Content = expectedSynth });
            });
            
            var librarianMock = SharedMocks.CreateLibrarianClientMock();
            var cfg = SharedMocks.CreateConfiguration();
            var logger = new NullLogger<ContextSynthesizer>();
            var slotQueueManager = new Mock<ISlotQueueManager>();

            // Ensure enqueued work runs inline in the test so the synthesizer's TCS is completed.
            slotQueueManager
                .Setup(q => q.EnqueueAsync(It.IsAny<int>(), It.IsAny<Func<CancellationToken, Task>>(),
                    It.IsAny<SlotQueuePriority>(), It.IsAny<CancellationToken>()))
                .Returns<int, Func<CancellationToken, Task>, SlotQueuePriority, CancellationToken>(async (slot, work,
                    pri, ct) =>
                {
                    await work(ct).ConfigureAwait(false);
                });
            
            var synthesizer = new ContextSynthesizer(llmMock.Object, slotQueueManager.Object, logger, cfg, librarianMock.Object);

            // Act
            var result = await synthesizer.ProcessAndInjectContextAsync(
                rawContextChunks: smallChunks,
                attachmentDescriptions: new List<string>(),
                userQuery: userQuery,
                currentConversation: currentConversation,
                sessionId: Guid.NewGuid(), // Dummy sessionId
                linkedCollectionNames: new List<string>(), // Dummy linkedCollectionNames
                modelSettings: null,
                ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(expectedSynth, result);
            llmMock.Verify(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}