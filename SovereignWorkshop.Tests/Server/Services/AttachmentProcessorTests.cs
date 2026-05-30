using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Tests.Helpers;
using Xunit;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.AudioProcessing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Configuration;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Tests.Server.Services;

public class AttachmentProcessorTests
{
    [Fact]
    public async Task ProcessAsync_WithDataUri_NonTextual_SavesAttachmentAndClearsDataUri()
    {
        // Arrange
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

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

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
    
        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(attachmentEntity);
        Assert.Null(attachmentEntity.Description); // Non-textual files have no description
        Assert.Contains(testRelativePath, attachmentEntity.RelativePath);

        Assert.Single(result);
        Assert.NotNull(result[0].AttachmentId);
        Assert.Null(result[0].DataUri);
    }
    
    [Fact]
    public async Task ProcessAsync_NoDataUri_ReturnsUnchangedContent()
    {
        // Arrange
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions
            { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var inMemoryConfig = new Dictionary<string, string?> { ["Illuminator:Enabled"] = "true" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(inMemoryConfig).Build();

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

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
        Assert.Single(result);
        Assert.Equal("Just a text message.", result[0].Text);
    }

    [Fact]
    public async Task ProcessAsync_StoreFails_LogsErrorAndReturnsOriginalContent()
    {
        // Arrange
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        mockAttachmentStore.Setup(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()))
            .ThrowsAsync(new IOException("Storage is full"));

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

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

        var testMediaType = "image/jpeg";
        var testFilename = "test.jpg";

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

        // On failure, the processor preserves the original content as fallback
        Assert.Single(result);
        Assert.Null(result[0].AttachmentId);
        Assert.NotNull(result[0].DataUri);
        Assert.Equal(testFilename, result[0].Text);
    }
    
    [Fact]
    public async Task ProcessAsync_TextFile_UsesLocalTextAsDescription()
    {
        // Arrange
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

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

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

        // Verify persisted Attachment entity contains a description derived from the file
        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(attachmentEntity);
        Assert.False(string.IsNullOrWhiteSpace(attachmentEntity.Description));
        Assert.Contains("line 0", attachmentEntity.Description); // basic sanity check that content was captured

        // Verify returned content part references the saved attachment and contains the description
        Assert.Single(result);
        Assert.Equal(testAttachmentId, result[0].AttachmentId);
        Assert.Null(result[0].DataUri);
        Assert.False(string.IsNullOrWhiteSpace(result[0].Description));
    }

    [Fact]
    public async Task ProcessAsync_ApplicationJson_AsTextual_DescriptionExtracted()
    {
        // Arrange
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var testAttachmentId = "json_attachment_id";
        var testFilename = "data.json";
        var testMediaType = "application/json";
        var testRelativePath = "test_session_id/json_attachment_id-data.json";
        var testSize = 100;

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
        var inMemoryConfig = new Dictionary<string, string?> { };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(inMemoryConfig).Build();

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

        // Ensure the local file exists with JSON content.
        var testBasePath = mockAttachmentOptions.Value.BasePath!;
        var expectedLocalPath = Path.GetFullPath(Path.Combine(testBasePath, testRelativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(expectedLocalPath)!);
        var fileContent = "{\"key\": \"value\", \"number\": 42}";
        File.WriteAllText(expectedLocalPath, fileContent);

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    DataUri = "data:application/json;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(fileContent)),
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

        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(attachmentEntity);
        Assert.Equal(fileContent, attachmentEntity.Description);

        Assert.Single(result);
        Assert.Equal(testAttachmentId, result[0].AttachmentId);
        Assert.Equal(fileContent, result[0].Description);
        Assert.Null(result[0].DataUri);
    }

    [Fact]
    public async Task ProcessAsync_NullContents_ReturnsEmptyList()
    {
        // Arrange
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions
            { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var configuration = new ConfigurationBuilder().Build();

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

        var clientRequest = new ClientRequestDto { contents = null };

        // Act
        var result = await processor.ProcessAsync(clientRequest, Guid.NewGuid());

        // Assert
        Assert.Empty(result);
        mockAttachmentStore.Verify(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_EmptyContents_ReturnsEmptyList()
    {
        // Arrange
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions
            { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var configuration = new ConfigurationBuilder().Build();

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

        var clientRequest = new ClientRequestDto { contents = new List<ServerMessageContentPart>() };

        // Act
        var result = await processor.ProcessAsync(clientRequest, Guid.NewGuid());

        // Assert
        Assert.Empty(result);
        mockAttachmentStore.Verify(s => s.SaveAttachmentAsync(
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<string>(), 
                It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_ExistingAttachmentEntity_DescriptionUpdated()
    {
        // Arrange
        var mockAttachmentStore = new Mock<IAttachmentStore>();
        var testAttachmentId = "existing_attachment_id";
        var testFilename = "notes.txt";
        var testMediaType = "text/plain";
        var testRelativePath = "test_session_id/existing_attachment_id-notes.txt";
        var testSize = 200;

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
        
        // Pre-existing attachment entity
        var existingEntity = new AttachmentEntity
        {
            Id = testAttachmentId,
            FileName = testFilename,
            ContentType = testMediaType,
            RelativePath = testRelativePath,
            Size = testSize,
            UploadedUtc = DateTime.UtcNow,
            Description = "Old description",
            SessionId = sessionId
        };
        dbContext.Attachments.Add(existingEntity);
        await dbContext.SaveChangesAsync();

        var mockAttachmentOptions = Options.Create(new AttachmentsOptions { ServeFilesFromStatic = true, BasePath = "/tmp/attachments" });
        var configuration = new ConfigurationBuilder().Build();

        var qaSynthesizer = new CallCenterQaSynthesizer(new LocalAudioProcessor(), new LocalSttEngine());

        var processor = new AttachmentProcessor(
            mockAttachmentStore.Object,
            new NullLogger<AttachmentProcessor>(),
            dbContext,
            mockAttachmentOptions,
            configuration, qaSynthesizer);

        var testBasePath = mockAttachmentOptions.Value.BasePath!;
        var expectedLocalPath = Path.GetFullPath(Path.Combine(testBasePath, testRelativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(expectedLocalPath)!);
        var fileContent = "Updated text content.";
        File.WriteAllText(expectedLocalPath, fileContent);

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    DataUri = "data:text/plain;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(fileContent)),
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

        var updatedEntity = await dbContext.Attachments.FirstOrDefaultAsync(e => e.Id == testAttachmentId);
        Assert.NotNull(updatedEntity);
        Assert.Equal(fileContent, updatedEntity.Description);
        Assert.Single(result);
        Assert.Equal(testAttachmentId, result[0].AttachmentId);
    }
}