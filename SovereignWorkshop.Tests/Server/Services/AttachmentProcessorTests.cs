using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Services;

namespace SovereignWorkshop.Tests.Server.Services;

public class AttachmentProcessorTests
{
    [Fact]
    public async Task ProcessAsync_WithDataUri_CallsIlluminatorAndSavesAttachment()
    {
        // Arrange
        var illuminatorClientMock = SharedMocks.CreateIlluminatorClientMock(mock =>
        {
            mock.Setup(c => c.UploadFileAndDescribeAsync(It.IsAny<Stream>(), It.IsAny<string>()))
                .ReturnsAsync(new FileReference("test.jpg", "http://localhost/uploads/test.jpg", "A beautiful test image"));
        });

        var attachmentStoreMock = new Mock<IAttachmentStore>();
        
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var dbContext = DbTestUtils.CreateApplicationDbContext(connection);
        
        // Create and save a session to satisfy the foreign key constraint
        var sessionId = Guid.NewGuid();
        var session = new SessionEntity { Id = sessionId, Name = "Test Session" };
        dbContext.Sessions.Add(session);
        await dbContext.SaveChangesAsync();

        var processor = new AttachmentProcessor(attachmentStoreMock.Object, new NullLogger<AttachmentProcessor>(), dbContext, illuminatorClientMock.Object);

        var clientRequest = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart>
            {
                new()
                {
                    DataUri = "data:image/jpeg;base64,UklGRiQAAABXRUJQVlA4IBgAAAAwAQCdASoBAAEAAgA0JaQAA3AA/v3AgAA=",
                    MediaType = "image/jpeg",
                    Text = "test.jpg"
                }
            }
        };

        // Act
        var result = await processor.ProcessAsync(clientRequest, sessionId);
        
        // Assert
        illuminatorClientMock.Verify(c => c.UploadFileAndDescribeAsync(It.IsAny<Stream>(), "test.jpg"), Times.Once);

        var attachmentEntity = await dbContext.Attachments.FirstOrDefaultAsync();
        Assert.NotNull(attachmentEntity);
        Assert.Equal("A beautiful test image", attachmentEntity.Description);
        Assert.Equal("http://localhost/uploads/test.jpg", attachmentEntity.RelativePath);

        Assert.Single(result);
        Assert.NotNull(result[0].AttachmentId);
        Assert.Null(result[0].DataUri);
    }
}
