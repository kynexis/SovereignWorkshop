using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian
{
    public class LibrarianRecoveryTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly LibrarianDbContext _db;

        public LibrarianRecoveryTests()
        {
            // In-memory sqlite connection that persists for the lifetime of the test
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();

            var options = new DbContextOptionsBuilder<LibrarianDbContext>()
                .UseSqlite(_connection)
                .Options;

            _db = new LibrarianDbContext(options);
            _db.Database.EnsureCreated();
        }

        public void Dispose()
        {
            _db?.Dispose();
            _connection?.Dispose();
        }

        [Fact]
        public async Task RecoveryHostedService_Invokes_LibrarianService_ForPendingDecisions()
        {
            // Arrange: create Book -> Part -> RevelationItem, then a pending ArchivalDecision that references the RevelationItem
            var book = new Book
            {
                Id = Guid.NewGuid(),
                Title = "recovery-book",
                CreatedUtc = DateTime.UtcNow
            };
            await _db.Books.AddAsync(book);
            await _db.SaveChangesAsync();

            var part = new Part
            {
                Id = Guid.NewGuid(),
                BookId = book.Id,
                Title = "recovery-part",
                Order = 1,
                CreatedUtc = DateTime.UtcNow
            };
            await _db.Parts.AddAsync(part);
            await _db.SaveChangesAsync();

            var revId = Guid.NewGuid();
            var rev = new RevelationItem
            {
                Id = revId,
                PartId = part.Id,
                Title = "recovery-rev",
                CanonicalText = "recovery canonical",
                CreatedUtc = DateTime.UtcNow
            };
            await _db.RevelationItems.AddAsync(rev);
            await _db.SaveChangesAsync(); // persist parent chain before child

            var ad = new ArchivalDecision
            {
                Id = Guid.NewGuid(),
                RevelationItemId = revId,
                Decision = "Pending",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            await _db.ArchivalDecisions.AddAsync(ad);
            await _db.SaveChangesAsync();

            // Mock ILibrarianService to verify EvaluateLayer1ForRevelationsAsync is called
            var librarianMock = new Mock<ILibrarianService>(MockBehavior.Strict);
            librarianMock
                .Setup(s => s.EvaluateLayer1ForRevelationsAsync(
                    It.Is<IEnumerable<Guid>>(ids => ids != null && ids.Contains(revId)),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Verifiable();

            // Because signature is EvaluateLayer1ForRevelationsAsync(IEnumerable<Guid>, string, CancellationToken),
            // set up correct mock:
            librarianMock = new Mock<ILibrarianService>(MockBehavior.Strict);
            librarianMock
                .Setup(s => s.EvaluateLayer1ForRevelationsAsync(
                    It.Is<IEnumerable<Guid>>(ids => ids != null && ids.Contains(revId)),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Verifiable();

            // Build service provider with our DbContext and the mocked ILibrarianService
            var services = new ServiceCollection();
            services.AddSingleton(_db);
            services.AddSingleton<ILibrarianService>(librarianMock.Object);
            services.AddLogging();
            var provider = services.BuildServiceProvider();

            var hostedService = new RecoveryHostedService(provider, new NullLogger<RecoveryHostedService>());

            // Act: start the hosted service (it runs recovery in background, but StartAsync returns quickly)
            await hostedService.StartAsync(CancellationToken.None);

            // Wait briefly to allow background run to complete (small timeout)
            await Task.Delay(500);

            // Assert
            librarianMock.Verify(s => s.EvaluateLayer1ForRevelationsAsync(
                It.Is<IEnumerable<Guid>>(ids => ids.Contains(revId)),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()), Times.Once);

            // Stop
            await hostedService.StopAsync(CancellationToken.None);
        }
    }
}