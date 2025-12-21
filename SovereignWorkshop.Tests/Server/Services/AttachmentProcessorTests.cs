using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading; // Ensure this is present and correct
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat; // Ensure this is present and correct
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Hubs;

namespace SovereignWorkshop.Tests.Server.Services;

public class AttachmentProcessorTests
{
    [Fact]
    public async Task ProcessAsync_WithDataUri_CallsIlluminatorAndSavesAttachment()
    {
        // Arrange
        var mockIlluminatorClient = SharedMocks.CreateIlluminatorClientMock(mock =>
        {
            mock.Setup(c => c.DescribeUrlAsync(It.IsAny<string>()))
                .ReturnsAsync("A beautiful test image description.");

            // NEW: prefer to resolve local file URI (AttachmentProcessor will call this helper first)
            mock.Setup(c => c.GetLocalFileUriAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string path, CancellationToken ct) => new Uri(Path.GetFullPath(path)).AbsoluteUri);

            // Ensure UploadAttachmentAsync is not required for the normal co-located case.
            mock.Setup(c => c.UploadAttachmentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);
        });

        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var testAttachmentId = "test_attachment_id";
        var testFilename = "test.jpg";
        var testMediaType = "image/jpeg";
        var testRelativePath = "test_session_id/test_attachment_id-test.jpg";
        var testSize = 1234;

        mockAttachmentStore.Setup(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), // DataUri
                It.IsAny<string>(), // FileName
                It.IsAny<string>(), // MediaType
                It.IsAny<Guid?>())) // SessionId
            .ReturnsAsync(new AttachmentMetadata(testAttachmentId, testFilename, testMediaType, testRelativePath, testSize, null));

        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);
        
        var sessionId = Guid.NewGuid();
        var session = new SessionEntity { Id = sessionId, Name = "Test Session" };
        dbContext.Sessions.Add(session);
        await dbContext.SaveChangesAsync();

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions
            { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var inMemoryConfig = new Dictionary<string, string?>
        {
            ["Illuminator:Enabled"] = "true",
            ["Illuminator:BaseUrl"] = "http://localhost:5293"
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(inMemoryConfig).Build();

        // Provide a real WorkshopModeService and a mocked HubContext so the constructor matches the updated AttachmentProcessor signature.
        var modeService = new WorkshopModeService();
        var mockClients = new Mock<IHubClients>();
        var mockClientProxy = new Mock<IClientProxy>();
        mockClients.Setup(c => c.All).Returns(mockClientProxy.Object);
        var mockHubContext = new Mock<IHubContext<ChatHub>>();
        mockHubContext.Setup(h => h.Clients).Returns(mockClients.Object);

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(), // Use NullLogger for testing
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            configuration,
            modeService,
            mockHubContext.Object);

        // Ensure the local file (returned in metadata.RelativePath) actually exists on disk so AttachmentProcessor
        // can find it and proceed to upload/describe it. Without this the processor throws FileNotFoundException
        // and the IIlluminatorClient will never be called.
        var testBasePath = mockAttachmentOptions.Value.BasePath!;
        var expectedLocalPath = Path.GetFullPath(Path.Combine(testBasePath, testRelativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(expectedLocalPath)!);
        // Write a small placeholder file (content is irrelevant for the test).
        File.WriteAllBytes(expectedLocalPath, new byte[] { 0x1, 0x2, 0x3 });

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    DataUri = "data:image/jpeg;base64,UklGRiQAAABXRUJQVlA4IBgAAAAwAQCdASoBAAEAAgA0JaQAA3AA/v3AgAA=",
                    MediaType = testMediaType,
                    Text = testFilename
                }
            }
        };

        // Act
        var result = await processor.ProcessAsync(clientRequest, sessionId);
        
        // Assert
        mockAttachmentStore.Verify(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()), Times.Once);
        
        // verify GetLocalFileUriAsync was called and UploadAttachmentAsync was NOT called in the happy path
        mockIlluminatorClient.Verify(c => c.GetLocalFileUriAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        mockIlluminatorClient.Verify(c => c.UploadAttachmentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // Describe should be called with a file:// URI (since GetLocalFileUriAsync returns that)
        mockIlluminatorClient.Verify(
            c => c.DescribeUrlAsync(It.Is<string>(url => url.StartsWith("file://") || url.StartsWith("file:/"))),
            Times.Once);

        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(attachmentEntity);
        Assert.Equal("A beautiful test image description.", attachmentEntity.Description);
        Assert.NotNull(attachmentEntity.RemoteUrl);
        // RemoteUrl should be the file:// URI in co-located scenario
        Assert.True(attachmentEntity.RemoteUrl.StartsWith("file://") || attachmentEntity.RemoteUrl.StartsWith("file:/"));
        // The DB stores the relative path; the public URL is constructed when calling the Illuminator.
        Assert.Contains(testRelativePath, attachmentEntity.RelativePath);

        Assert.Single(result);
        Assert.NotNull(result[0].AttachmentId);
        Assert.Null(result[0].DataUri);
    }
    
    [Fact]
    public async Task ProcessAsync_NoDataUri_ReturnsUnchangedContent()
    {
        // Arrange
        var mockIlluminatorClient = new Mock<IIlluminatorClient>();
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions
            { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var inMemoryConfig = new Dictionary<string, string?> { ["Illuminator:Enabled"] = "true" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(inMemoryConfig).Build();

        var modeService = new WorkshopModeService();
        var mockClients = new Mock<IHubClients>();
        var mockClientProxy = new Mock<IClientProxy>();
        mockClients.Setup(c => c.All).Returns(mockClientProxy.Object);
        var mockHubContext = new Mock<IHubContext<ChatHub>>();
        mockHubContext.Setup(h => h.Clients).Returns(mockClients.Object);

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            configuration,
            modeService,
            mockHubContext.Object);

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    Text = "Just a text message.",
                    DataUri = null // No DataUri
                }
            }
        };

        // Act
        var result = await processor.ProcessAsync(clientRequest, Guid.NewGuid());

        // Assert
        mockAttachmentStore.Verify(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()), Times.Never);
        mockIlluminatorClient.Verify(c => c.DescribeUrlAsync(It.IsAny<string>()), Times.Never);
        Assert.Single(result);
        Assert.Equal("Just a text message.", result[0].Text);
    }

    [Fact]
    public async Task ProcessAsync_IlluminatorCallFails_LogsErrorAndReturnsOriginalContent()
    {
        // Arrange
        var mockIlluminatorClient = SharedMocks.CreateIlluminatorClientMock(mock =>
        {
            mock.Setup(c => c.DescribeUrlAsync(It.IsAny<string>()))
                .ThrowsAsync(new HttpRequestException("Illuminator service is down."));
        });

        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var testAttachmentId = "test_attachment_id";
        var testFilename = "test.jpg";
        var testMediaType = "image/jpeg";
        var testRelativePath = "test_session_id/test_attachment_id-test.jpg";
        var testSize = 1234;

        mockAttachmentStore.Setup(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()))
            .ReturnsAsync(new AttachmentMetadata(testAttachmentId, testFilename, testMediaType, testRelativePath, testSize, null));

        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);
        
        var sessionId = Guid.NewGuid();
        var session = new SessionEntity { Id = sessionId, Name = "Test Session" };
        dbContext.Sessions.Add(session);
        await dbContext.SaveChangesAsync();

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions
            { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var inMemoryConfig = new Dictionary<string, string?>
        {
            ["Illuminator:Enabled"] = "true",
            ["Illuminator:BaseUrl"] = "http://localhost:5293"
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(inMemoryConfig).Build();

        var modeService = new WorkshopModeService();
        var mockClients = new Mock<IHubClients>();
        var mockClientProxy = new Mock<IClientProxy>();
        mockClients.Setup(c => c.All).Returns(mockClientProxy.Object);
        var mockHubContext = new Mock<IHubContext<ChatHub>>();
        mockHubContext.Setup(h => h.Clients).Returns(mockClients.Object);

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(), // Use NullLogger for testing
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            configuration,
            modeService,
            mockHubContext.Object);

        // Ensure the local file (returned in metadata.RelativePath) actually exists on disk so AttachmentProcessor
        // can find it and proceed to upload/describe it. Without this the processor throws FileNotFoundException
        // and the IIlluminatorClient will never be called.
        var testBasePath = mockAttachmentOptions.Value.BasePath!;
        var expectedLocalPath = Path.GetFullPath(Path.Combine(testBasePath, testRelativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(expectedLocalPath)!);
        // Write a small placeholder file (content is irrelevant for the test).
        File.WriteAllBytes(expectedLocalPath, new byte[] { 0x1, 0x2, 0x3 });

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    DataUri = "data:image/jpeg;base64,UklGRiQAAABXRUJQVlA4IBgAAAAwAQCdASoBAAEAAgA0JaQAA3AA/v3AgAA=",
                    MediaType = testMediaType,
                    Text = testFilename
                }
            }
        };

        // Act
        var result = await processor.ProcessAsync(clientRequest, sessionId);

        // Assert
        mockAttachmentStore.Verify(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()), Times.Once);

        // DescribeUrlAsync was invoked but threw (mock). The processor still saved the attachment and set RemoteUrl.
        mockIlluminatorClient.Verify(c => c.DescribeUrlAsync(It.IsAny<string>()), Times.Once);

        // Because our implementation now persists attachments even when Describe fails, we expect:
        // - result contains the attachment with AttachmentId set
        // - DataUri cleared (we persist file and pass AttachmentId to LLM context)
        Assert.Single(result);
        Assert.NotNull(result[0].AttachmentId);
        Assert.Null(result[0].DataUri);
    }
    
    [Fact]
    public async Task ProcessAsync_IlluminatorDisabled_TextFile_UsesLocalTextAsDescription()
    {
        // Arrange
        var mockIlluminatorClient = new Mock<IIlluminatorClient>(MockBehavior.Strict);
        // When Illuminator is disabled, we expect no calls to the illuminator client.
        // So do not setup any methods on the mock (Strict will throw if called).

        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var testAttachmentId = "text_attachment_id";
        var testFilename = "notes.md";
        var testMediaType = "text/markdown";
        var testRelativePath = "test_session_id/text_attachment_id-notes.md";
        var testSize = 4321;

        mockAttachmentStore.Setup(s => s.SaveAttachmentAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Guid?>()))
            .ReturnsAsync(new AttachmentMetadata(testAttachmentId, testFilename, testMediaType, testRelativePath, testSize, null));

        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);

        var sessionId = Guid.NewGuid();
        var session = new SessionEntity { Id = sessionId, Name = "Test Session" };
        dbContext.Sessions.Add(session);
        await dbContext.SaveChangesAsync();

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var inMemoryConfig = new Dictionary<string, string?> { ["Illuminator:Enabled"] = "false" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(inMemoryConfig).Build();

        var modeService = new WorkshopModeService();
        var mockClients = new Mock<IHubClients>();
        var mockClientProxy = new Mock<IClientProxy>();
        mockClients.Setup(c => c.All).Returns(mockClientProxy.Object);
        var mockHubContext = new Mock<IHubContext<ChatHub>>();
        mockHubContext.Setup(h => h.Clients).Returns(mockClients.Object);

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            configuration,
            modeService,
            mockHubContext.Object);

        // Ensure the local file exists and contains text we can use as a preview.
        var testBasePath = mockAttachmentOptions.Value.BasePath!;
        var expectedLocalPath = Path.GetFullPath(Path.Combine(testBasePath, testRelativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(expectedLocalPath)!);
        var fileContent = string.Join(Environment.NewLine, Enumerable.Range(0, 30).Select(i => $"line {i}")); // multi-line content
        File.WriteAllText(expectedLocalPath, fileContent);

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    DataUri = "data:text/markdown;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(fileContent)),
                    MediaType = testMediaType,
                    Text = testFilename
                }
            }
        };

        // Act
        var result = await processor.ProcessAsync(clientRequest, sessionId);

        // Assert
        mockAttachmentStore.Verify(s => s.SaveAttachmentAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<Guid?>()), Times.Once);

        // Illuminator should not be called when disabled
        mockIlluminatorClient.VerifyNoOtherCalls();

        // Verify persisted Attachment entity contains a description derived from the file
        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(attachmentEntity);
        Assert.False(string.IsNullOrWhiteSpace(attachmentEntity.Description));
        Assert.Contains("line 0", attachmentEntity.Description); // basic sanity check that content was captured
        Assert.Null(attachmentEntity.RemoteUrl); // no remote URL when illuminator disabled

        // Verify returned content part references the saved attachment and contains the description
        Assert.Single(result);
        Assert.Equal(testAttachmentId, result[0].AttachmentId);
        Assert.Null(result[0].DataUri);
        Assert.False(string.IsNullOrWhiteSpace(result[0].Description));
    }
}
