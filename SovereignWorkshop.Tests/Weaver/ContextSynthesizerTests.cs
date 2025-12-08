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
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Weaver.Services;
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
            {
                new ServerMessage { SemanticRole = "user", Contents = new List<ServerMessageContentPart>{ new("hi") } }
            };

            // Mock ILibrarianClient not used in this test because we will pass rawContextChunks directly,
            // but create a mock for DI completeness
            var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Loose);

            // Mock ILLMClient to return a deterministic synthesized string
            var llmMock = new Mock<ILLMClient>(MockBehavior.Strict);
            var expectedSynth = "SYNTHESIZED CONTEXT BLOCK";

            llmMock.Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = expectedSynth });

            // Build ContextSynthesizer with mocks
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
            var logger = new NullLogger<ContextSynthesizer>();
            var synthesizer = new ContextSynthesizer(llmMock.Object, logger, cfg, librarianMock.Object);

            // Act
            var result = await synthesizer.ProcessAndInjectContextAsync(
                rawContextChunks: smallChunks,
                userQuery: userQuery,
                currentConversation: currentConversation,
                modelSettings: null,
                ct: CancellationToken.None);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(expectedSynth, result);

            llmMock.Verify(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}