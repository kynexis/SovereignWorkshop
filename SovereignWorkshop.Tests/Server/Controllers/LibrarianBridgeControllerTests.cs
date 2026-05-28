using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Server.Controllers;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Tests.Helpers;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Controllers
{
    public class LibrarianBridgeControllerTests
    {
        [Fact]
        public async Task LinkSessionToCollection_StoresCollectionIdAndCachedName_OnSession()
        {
            // Arrange: in-memory sqlite
            await using var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            try
            {
                await using var db = DbTestUtils.CreateApplicationDbContext(connection);

                // Create a session row to update
                var session = new SessionEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "test-session",
                    CreatedUtc = DateTime.UtcNow
                };
                db.Sessions.Add(session);
                await db.SaveChangesAsync();

                // Fake ILibrarianClient that returns one collection matching our DTO
                var collectionId = Guid.NewGuid();
                var collectionName = "my-collection";
                var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Strict);
                librarianMock
                    .Setup(c => c.ListCollectionsAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new List<CollectionInfoDto>
                    {
                        new CollectionInfoDto { Id = collectionId, Name = collectionName }
                    });

                // Minimal required dependencies for controller
                var httpFactoryMock = new Mock<System.Net.Http.IHttpClientFactory>();
                var cfgMock = new Mock<Microsoft.Extensions.Configuration.IConfiguration>();
                var logger = NullLogger<LibrarianBridgeController>.Instance;

                var controller = new LibrarianBridgeController(logger, librarianMock.Object, httpFactoryMock.Object, cfgMock.Object, db);

                // Build request DTO matching controller's LinkCollectionByIdDto
                var dto = new LibrarianBridgeController.LinkCollectionByIdDto
                {
                    CollectionId = collectionId,
                    CachedCollectionName = "cached-name-from-client"
                };

                // Act
                var result = await controller.LinkSessionToCollection(session.Id, dto, CancellationToken.None);

                // Assert result is 200/Ok
                Assert.IsType<OkObjectResult>(result);

                // Reload from DB and assert persisted values
                var persisted = await db.Sessions.FindAsync(new object[] { session.Id }, CancellationToken.None);
                Assert.NotNull(persisted);
                Assert.Equal(collectionId, persisted.CollectionId);
                Assert.Equal(dto.CachedCollectionName, persisted.CachedCollectionName);
            }
            finally
            {
                await connection.CloseAsync();
            }
        }

        [Fact]
        public async Task LinkSessionToCollection_ReturnsBadRequest_WhenCollectionNotFoundInLibrarian()
        {
            // Arrange: in-memory sqlite
            await using var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            try
            {
                await using var db = DbTestUtils.CreateApplicationDbContext(connection);

                var session = new SessionEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "test-session-2",
                    CreatedUtc = DateTime.UtcNow
                };
                db.Sessions.Add(session);
                await db.SaveChangesAsync();

                // Librarian client returns empty list -> validation should fail
                var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Strict);
                librarianMock
                    .Setup(c => c.ListCollectionsAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new List<CollectionInfoDto>());

                var httpFactoryMock = new Mock<System.Net.Http.IHttpClientFactory>();
                var cfgMock = new Mock<Microsoft.Extensions.Configuration.IConfiguration>();
                var logger = NullLogger<LibrarianBridgeController>.Instance;

                var controller = new LibrarianBridgeController(logger, librarianMock.Object, httpFactoryMock.Object, cfgMock.Object, db);

                var dto = new LibrarianBridgeController.LinkCollectionByIdDto
                {
                    CollectionId = Guid.NewGuid(), // some id that isn't returned by the mock
                    CachedCollectionName = "does-not-matter"
                };

                // Act
                var result = await controller.LinkSessionToCollection(session.Id, dto, CancellationToken.None);

                // Assert BadRequest result due to collection validation failure
                Assert.IsType<BadRequestObjectResult>(result);

                // Ensure session unchanged
                var persisted = await db.Sessions.FindAsync(new object[] { session.Id }, CancellationToken.None);
                Assert.NotNull(persisted);
                Assert.Null(persisted.CollectionId);
                Assert.Null(persisted.CachedCollectionName);
            }
            finally
            {
                await connection.CloseAsync();
            }
        }
        
        [Fact]
        public async Task LinkSessionToCollection_UsesLibrarianNameWhenCachedNameNotProvided()
        {
            // Arrange: in-memory sqlite
            await using var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            try
            {
                await using var db = DbTestUtils.CreateApplicationDbContext(connection);

                // Create session row
                var session = new SessionEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "session-without-cached-name",
                    CreatedUtc = DateTime.UtcNow
                };
                db.Sessions.Add(session);
                await db.SaveChangesAsync();

                // Librarian returns a collection with a display name
                var collectionId = Guid.NewGuid();
                var librarianCollectionName = "librarian-provided-name";
                var librarianMock = new Mock<ILibrarianClient>(MockBehavior.Strict);
                librarianMock
                    .Setup(c => c.ListCollectionsAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new List<CollectionInfoDto>
                    {
                        new CollectionInfoDto { Id = collectionId, Name = librarianCollectionName }
                    });

                var httpFactoryMock = new Mock<System.Net.Http.IHttpClientFactory>();
                var cfgMock = new Mock<Microsoft.Extensions.Configuration.IConfiguration>();
                var logger = NullLogger<LibrarianBridgeController>.Instance;

                var controller = new LibrarianBridgeController(logger, librarianMock.Object, httpFactoryMock.Object, cfgMock.Object, db);

                // Build dto WITHOUT providing CachedCollectionName (null)
                var dto = new LibrarianBridgeController.LinkCollectionByIdDto
                {
                    CollectionId = collectionId,
                    CachedCollectionName = null
                };

                // Act
                var result = await controller.LinkSessionToCollection(session.Id, dto, CancellationToken.None);

                // Assert OK and that the session row cached name equals the librarian's collection name
                Assert.IsType<OkObjectResult>(result);

                var persisted = await db.Sessions.FindAsync(new object[] { session.Id }, CancellationToken.None);
                Assert.NotNull(persisted);
                Assert.Equal(collectionId, persisted.CollectionId);
                Assert.Equal(librarianCollectionName, persisted.CachedCollectionName);
            }
            finally
            {
                await connection.CloseAsync();
            }
        }
    }
}