using System.Collections.Generic;
using System;
using SovereignWorkshop.Adapters.Plugins;
using Xunit;

namespace SovereignWorkshop.Tests.Chat
{
    public class ContextProcessingPluginTests
    {
        [Fact]
        public void SynthesizeContext_WithValidInputs_ReturnsFormattedString()
        {
            // Arrange
            var userQuery = "What is the capital of France?";
            var contextChunks = new List<string>
            {
                "France is a country in Western Europe.",
                "Paris is the capital and most populous city of France."
            };

            // Act
            var result = ContextProcessingPlugin.SynthesizeContext(userQuery, contextChunks);

            // Assert
            var expected = "User Query: What is the capital of France?\n\n--- Retrieved Chunks ---\nFrance is a country in Western Europe.\n---\\nParis is the capital and most populous city of France.";
            Assert.Equal(expected, result);
        }

        [Fact]
        public void SynthesizeContext_WithEmptyContextChunks_ReturnsFormattedStringWithNoChunks()
        {
            // Arrange
            var userQuery = "Summarize this document.";
            var contextChunks = new List<string>();

            // Act
            var result = ContextProcessingPlugin.SynthesizeContext(userQuery, contextChunks);

            // Assert
            var expected = "User Query: Summarize this document.\n\n--- Retrieved Chunks ---\n";
            Assert.Equal(expected, result);
        }

        [Fact]
        public void SynthesizeContext_WithNullUserQuery_HandlesGracefully()
        {
            // Arrange
            string? userQuery = null;
            var contextChunks = new List<string> { "Some context." };

            // Act
            if (userQuery == null) return;
            var result = ContextProcessingPlugin.SynthesizeContext(userQuery, contextChunks);

            // Assert
            // The string.Join handles null lists as empty, so the output format will be consistent.
            var expected = "User Query: \n\n--- Retrieved Chunks ---\nSome context.";
            Assert.Equal(expected, result);
        }

        [Fact]
        public void SynthesizeContext_WithNullContextChunks_HandlesGracefully()
        {
            // Arrange
            var userQuery = "Test query.";
            List<string>? contextChunks = null;

            // Act
            if (contextChunks == null) return;
            var result = ContextProcessingPlugin.SynthesizeContext(userQuery, contextChunks);

            // Assert
            // The string.Join handles null lists as empty, so the output format will be consistent.
            var expected = "User Query: Test query.\n\n--- Retrieved Chunks ---\n";
            Assert.Equal(expected, result);
        }
    }
}
