using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading; // Ensure this is present and correct
using System.Threading.Tasks;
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

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var mockConfiguration = new Mock<IConfiguration>();
        mockConfiguration.Setup(c => c["Illuminator:BaseUrl"]).Returns("http://localhost:5293");

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(), // Use NullLogger for testing
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            mockConfiguration.Object);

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

        // Ensure we uploaded the local file to the Illuminator (UploadAttachmentAsync) and then described the returned hosted URL.
        mockIlluminatorClient.Verify(c => c.UploadAttachmentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
        mockIlluminatorClient.Verify(
            c => c.DescribeUrlAsync(It.Is<string>(url => url.StartsWith("http://localhost:5293/uploads/"))),
            Times.Once);

        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(attachmentEntity);
        Assert.Equal("A beautiful test image description.", attachmentEntity.Description);
        Assert.NotNull(attachmentEntity.RemoteUrl);
        Assert.StartsWith("http://localhost:5293/uploads/", attachmentEntity.RemoteUrl);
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
        
        var mockAttachmentOptions = Options.Create(new AttachmentsOptions { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var mockConfiguration = new Mock<IConfiguration>();

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            mockConfiguration.Object);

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

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var mockConfiguration = new Mock<IConfiguration>();
        mockConfiguration.Setup(c => c["Illuminator:BaseUrl"]).Returns("http://localhost:5293");

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(), // Use NullLogger for testing
            dbContext,
            mockIlluminatorClient.Object,
            mockAttachmentOptions,
            mockConfiguration.Object);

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
        mockIlluminatorClient.Verify(c => c.DescribeUrlAsync(It.IsAny<string>()), Times.Once);
        
        // Ensure no attachment ID is set in the returned content part if processing fails
        Assert.Single(result);
        Assert.Null(result[0].AttachmentId); // Should not have attachment ID if Illuminator failed
        Assert.NotNull(result[0].DataUri); // DataUri should be preserved
    }
}
