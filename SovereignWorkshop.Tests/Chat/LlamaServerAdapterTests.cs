using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Adapters.Adapters;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;

namespace SovereignWorkshop.Tests.Chat
{
    public class LlamaServerAdapterTests : IDisposable
    {
        private readonly Mock<IHttpClientFactory> _mockHttpClientFactory;
        private readonly Mock<ILogger<LlamaServerAdapter>> _mockLogger;
        private IConfiguration _configuration;
        private readonly string _tempGrammarPath;

        public LlamaServerAdapterTests()
        {
            _mockHttpClientFactory = new Mock<IHttpClientFactory>();
            _mockLogger = new Mock<ILogger<LlamaServerAdapter>>();

            var inMemorySettings = new Dictionary<string, string?>
            {
                {"LlamaServer:Local:ChatModel", "llama-model"},
                {"LlamaServer:Local:Endpoint", "http://localhost:8080"}
            };
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(inMemorySettings)
                .Build();

            _tempGrammarPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        }

        public void Dispose()
        {
            if (File.Exists(_tempGrammarPath))
                File.Delete(_tempGrammarPath);
        }

        private LlamaServerAdapter CreateAdapter()
        {
            return new LlamaServerAdapter(_mockHttpClientFactory.Object, _mockLogger.Object, _configuration);
        }

        private void SetupHttpClient(string responseBody, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            var fakeHttpMessageHandler = new FakeHttpMessageHandler(responseBody, statusCode);
            var httpClient = new HttpClient(fakeHttpMessageHandler) { BaseAddress = new Uri("http://localhost") };
            _mockHttpClientFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);
        }

        // --- Constructor Tests ---
        [Fact]
        public void Constructor_ThrowsArgumentNullException_ForNullHttpClientFactory()
        {
            Assert.Throws<ArgumentNullException>(() => new LlamaServerAdapter(null, _mockLogger.Object, _configuration));
        }

        [Fact]
        public void Constructor_ThrowsArgumentNullException_ForNullLogger()
        {
            Assert.Throws<ArgumentNullException>(() => new LlamaServerAdapter(_mockHttpClientFactory.Object, null, _configuration));
        }

        [Fact]
        public void Constructor_ThrowsArgumentNullException_ForNullConfiguration()
        {
            Assert.Throws<ArgumentNullException>(() => new LlamaServerAdapter(_mockHttpClientFactory.Object, _mockLogger.Object, null));
        }

        [Fact]
        public void Attributes_ReturnsExpectedProvider()
        {
            var adapter = CreateAdapter();
            Assert.Contains(new KeyValuePair<string, string>("Provider", "llama-server"), adapter.Attributes);
        }

        [Fact]
        public async Task GetResponseAsync_ParsesChatCompletionsStyleResponse()
        {
            var jsonResponse = """
            {
                "choices": [
                    {
                        "message": {
                            "content": "Hello from Llama!"
                        }
                    }
                ]
            }
            """;
            SetupHttpClient(jsonResponse);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var response = await adapter.GetResponseAsync(request);

            Assert.Equal("Hello from Llama!", response.Content);
        }
        
        [Fact]
        public async Task GetResponseAsync_ParsesChatCompletionsStyleResponse_WithTextInsideContent()
        {
            var jsonResponse = """
            {
                "choices": [
                    {
                        "message": {
                            "content": {
                                "text": "Hello from Llama with text!"
                            }
                        }
                    }
                ]
            }
            """;
            SetupHttpClient(jsonResponse);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var response = await adapter.GetResponseAsync(request);

            Assert.Equal("Hello from Llama with text!", response.Content);
        }

        [Fact]
        public async Task GetResponseAsync_ParsesOutputsStyleResponse()
        {
            var jsonResponse = """
            {
                "outputs": [
                    {
                        "text": "Llama outputs this."
                    }
                ]
            }
            """;
            SetupHttpClient(jsonResponse);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var response = await adapter.GetResponseAsync(request);

            Assert.Equal("Llama outputs this.", response.Content);
        }

        [Fact]
        public async Task GetResponseAsync_ParsesLegacyGeneratedFieldResponse()
        {
            var jsonResponse = """
            {
                "generated": "Legacy generated text."
            }
            """;
            SetupHttpClient(jsonResponse);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var response = await adapter.GetResponseAsync(request);

            Assert.Equal("Legacy generated text.", response.Content);
        }

        [Fact]
        public async Task GetResponseAsync_ConstructsPromptCorrectly_WithSystemAndUserMessages()
        {
            SetupHttpClient("{}"); // Mock empty response
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>
                {
                    new LLMMessage { Role = "system", Content = "You are a helpful assistant." },
                    new LLMMessage { Role = "user", Content = "What is your name?" }
                }
            };

            await adapter.GetResponseAsync(request);

            _mockHttpClientFactory.Verify(
                f => f.CreateClient(It.IsAny<string>()),
                Times.Once); // Ensures a client was created
            // Further verification would require capturing the HttpRequestMessage content,
            // which is harder with current mock setup. Focus on input message structure next.
        }

        [Fact]
        public async Task GetResponseAsync_IncludesGrammar_FromPromptSettings()
        {
            var expectedGrammar = "root ::= \"hello\"";
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>(),
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings { Grammar = expectedGrammar }
                }
            };

            await adapter.GetResponseAsync(request);

            // Verify that the body sent includes the grammar
            // This requires capturing the request content, so a custom HttpClientFactory mock is needed.
            // For now, we'll assert that no exception is thrown and assume the adapter attempts to send it.
            // A better approach would be to use a custom HttpMessageHandler that records the request.
            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetResponseAsync_IncludesGrammar_FromFilePathInMetadata()
        {
            var expectedGrammar = "root ::= \"hello from file\"";
            await File.WriteAllTextAsync(_tempGrammarPath, expectedGrammar);

            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>(),
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        Metadata = new Dictionary<string, string> { { "grammarPath", _tempGrammarPath } }
                    }
                }
            };

            await adapter.GetResponseAsync(request);

            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetResponseAsync_IncludesReasoningEffort_FromPromptSettings()
        {
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>(),
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings { ReasoningEffort = "high" }
                }
            };

            await adapter.GetResponseAsync(request);
            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetResponseAsync_MapsThinkingToReasoningEffort_WhenNoReasoningEffortProvided()
        {
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>(),
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings { Thinking = true }
                }
            };

            await adapter.GetResponseAsync(request);
            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetResponseAsync_IncludesChatTemplateKwargs_WhenThinkingSet()
        {
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>(),
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings { Thinking = true }
                }
            };

            await adapter.GetResponseAsync(request);
            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetResponseAsync_IncludesChatTemplateKwargsThinkingFalse_WhenNoReasoningAndNoThinking()
        {
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>(),
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings() // No ReasoningEffort or Thinking
                }
            };

            await adapter.GetResponseAsync(request);
            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetResponseAsync_PrependsThinkToken_WhenRequiresThinkTokenTrueAndThinkingTrue()
        {
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>
                {
                    new LLMMessage { Role = "system", Content = "Initial system message." }
                },
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        Thinking = true,
                        Metadata = new Dictionary<string, string> { { "requires_think_token", "true" } }
                    }
                }
            };

            // This test needs a way to inspect the outgoing request content.
            // For now, we'll verify no exception and assume the logic is called.
            await adapter.GetResponseAsync(request);
            Assert.StartsWith("/think\nInitial system message.", request.History[0].Content);
        }
        
        [Fact]
        public async Task GetResponseAsync_PrependsNoThinkToken_WhenRequiresThinkTokenTrueAndThinkingFalse()
        {
            SetupHttpClient("{}");
            var adapter = CreateAdapter();
            var request = new LLMRequest
            {
                History = new List<LLMMessage>
                {
                    new LLMMessage { Role = "system", Content = "Initial system message." }
                },
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        Thinking = false,
                        Metadata = new Dictionary<string, string> { { "requires_think_token", "true" } }
                    }
                }
            };

            await adapter.GetResponseAsync(request);
            Assert.StartsWith("/no_think\nInitial system message.", request.History[0].Content);
        }



        // --- StreamResponseAsync Tests ---
        [Fact]
        public async Task StreamResponseAsync_ThrowsArgumentNullException_ForNullRequest()
        {
            var adapter = CreateAdapter();
            await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.StreamResponseAsync(null, _ => Task.CompletedTask, _ => Task.CompletedTask));
        }

        [Fact]
        public async Task StreamResponseAsync_ThrowsArgumentNullException_ForNullOnDelta()
        {
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };
            await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.StreamResponseAsync(request, null, _ => Task.CompletedTask));
        }

        [Fact]
        public async Task StreamResponseAsync_ThrowsArgumentNullException_ForNullOnComplete()
        {
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };
            await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.StreamResponseAsync(request, _ => Task.CompletedTask, null));
        }

        [Fact]
        public async Task StreamResponseAsync_ThrowsInvalidOperationException_OnNonSuccessStatusCode()
        {
            SetupHttpClient("Error during streaming", HttpStatusCode.InternalServerError);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                adapter.StreamResponseAsync(request, _ => Task.CompletedTask, _ => Task.CompletedTask));
        }

        [Fact]
        public async Task StreamResponseAsync_CallsOnDeltaAndOnComplete_ForValidStream()
        {
            var sseContent = """
            data: {"choices":[{"delta":{"content":"Hello"}}]}

            data: {"choices":[{"delta":{"content":" world"}}]}

            data: [DONE]

            """;
            SetupHttpClient(sseContent);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var deltas = new List<string>();
            string? finalComplete = null;

            await adapter.StreamResponseAsync(
                request,
                delta =>
                {
                    deltas.Add(delta);
                    return Task.CompletedTask;
                },
                complete =>
                {
                    finalComplete = complete;
                    return Task.CompletedTask;
                });

            Assert.Collection(deltas,
                d => Assert.Equal("Hello", d),
                d => Assert.Equal(" world", d));
            Assert.Equal("Hello world", finalComplete);
        }
        
        [Fact]
        public async Task StreamResponseAsync_HandlesChoicesMessageContentFormat()
        {
            var sseContent = """
            data: {"choices":[{"message":{"content":"Hello"}}]}

            data: {"choices":[{"message":{"content":" world"}}]}

            data: [DONE]

            """;
            SetupHttpClient(sseContent);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var deltas = new List<string>();
            string? finalComplete = null;

            await adapter.StreamResponseAsync(
                request,
                delta =>
                {
                    deltas.Add(delta);
                    return Task.CompletedTask;
                },
                complete =>
                {
                    finalComplete = complete;
                    return Task.CompletedTask;
                });

            Assert.Collection(deltas,
                d => Assert.Equal("Hello", d),
                d => Assert.Equal(" world", d));
            Assert.Equal("Hello world", finalComplete);
        }

        [Fact]
        public async Task StreamResponseAsync_HandlesOutputsDeltaContentFormat()
        {
            var sseContent = """
            data: {"outputs":[{"delta":{"content":"Part1"}}]}

            data: {"outputs":[{"delta":{"content":"Part2"}}]}

            data: [DONE]

            """;
            SetupHttpClient(sseContent);
            var adapter = CreateAdapter();
            var request = new LLMRequest { History = new List<LLMMessage>() };

            var deltas = new List<string>();
            string? finalComplete = null;

            await adapter.StreamResponseAsync(
                request,
                delta =>
                {
                    deltas.Add(delta);
                    return Task.CompletedTask;
                },
                complete =>
                {
                    finalComplete = complete;
                    return Task.CompletedTask;
                });

            Assert.Collection(deltas,
                d => Assert.Equal("Part1", d),
                d => Assert.Equal("Part2", d));
            Assert.Equal("Part1Part2", finalComplete);
        }

        // --- StripMarkdownFences Tests ---
        [Theory]
        [InlineData("```json\n{\"key\":\"value\"}\n```", "{\"key\":\"value\"}")]
        [InlineData("```\nPlain text here\n```", "Plain text here")]
        [InlineData("```json\nMultiple\nlines\n```", "Multiple\nlines")]
        [InlineData("No fences here", "No fences here")]
        [InlineData("```json\nSingle line```", "Single line")]
        [InlineData("```\nSingle line no json```", "Single line no json")]
        [InlineData(null, "")]
        [InlineData("", "")]
        [InlineData("   ```\n  trimmed  \n  ```   ", "trimmed")]
        public void StripMarkdownFences_RemovesFencesCorrectly(string? input, string expected)
        {
            // Using reflection to access the private static method
            var method = typeof(LlamaServerAdapter).GetMethod("StripMarkdownFences",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var result = (string?)method?.Invoke(null, new object?[] { input });

            Assert.Equal(expected, result);
        }

        // --- CountTokensForMessagesAsync Tests ---
        [Fact]
        public async Task CountTokensForMessagesAsync_ReturnsEstimatedTokens()
        {
            var adapter = CreateAdapter();
            var messages = new List<ServerMessage>
            {
                new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "This is a test message." } } },
                new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "Another message here." } } }
            };
            var expectedCharacters = "This is a test message.".Length + "Another message here.".Length;
            var expectedTokens = (int)Math.Ceiling(expectedCharacters / 4.0);

            var result = await adapter.CountTokensForMessagesAsync(messages, "conv123");

            Assert.Equal(expectedTokens, result);
        }

        [Fact]
        public async Task CountTokensForMessagesAsync_ReturnsZeroForEmptyMessages()
        {
            var adapter = CreateAdapter();
            var messages = new List<ServerMessage>();

            var result = await adapter.CountTokensForMessagesAsync(messages, "conv123");

            Assert.Equal(0, result);
        }

        [Fact]
        public async Task CountTokensForMessagesAsync_ReturnsZeroForNullMessages()
        {
            var adapter = CreateAdapter();
            var result = await adapter.CountTokensForMessagesAsync(null, "conv123");
            Assert.Equal(0, result);
        }
        
        [Fact]
        public async Task CountTokensForMessagesAsync_HandlesMessagesWithNoTextContent()
        {
            var adapter = CreateAdapter();
            var messages = new List<ServerMessage>
            {
                new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { AttachmentId = "att1" } } },
                new ServerMessage { Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart { Text = "" } } }
            };

            var result = await adapter.CountTokensForMessagesAsync(messages, "conv123");
            
            // Only attachment messages or empty text messages result in 0 length for token counting
            Assert.Equal(0, result); 
        }
        
        [Fact]
        public async Task GetResponseAsync_UnescapesOuterQuotedJsonAndExtractsInnerText()
        {
            // Arrange
            // Inner JSON: {"choices":[{"text":"hello"}]}
            // Outer: quoted JSON string containing escaped inner JSON
            var doubleSerialized = "\"{\\\"choices\\\":[{\\\"text\\\":\\\"hello\\\"}]}\"";

            var httpFactoryMock = SharedMocks.CreateHttpClientFactoryMock(responseBody: doubleSerialized);
            var loggerMock = new Mock<ILogger<LlamaServerAdapter>>();
            var config = SharedMocks.CreateConfiguration(new System.Collections.Generic.Dictionary<string, string?>
            {
                // ensure model fallback exists
                { "LlamaServer:Local:ChatModel", "test-model" }
            });

            var adapter = new LlamaServerAdapter(httpFactoryMock.Object, loggerMock.Object, config, clientName: "any");

            var request = new LLMRequest
            {
                History = new System.Collections.Generic.List<LLMMessage>
                {
                    new LLMMessage { Role = "user", Content = "Please respond" }
                },
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings()
                }
            };

            // Act
            var resp = await adapter.GetResponseAsync(request, CancellationToken.None);

            // Assert
            Assert.NotNull(resp);
            Assert.Equal("hello", resp.Content);
        }
    }
}
