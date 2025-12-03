using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Repositories;
using Xunit;

namespace SovereignWorkshop.Tests
{
    public class EfSessionRepositoryTests
    {
        // Helper to create an in-memory Sqlite-backed ApplicationDbContext where constraints are enforced.
        private static ApplicationDbContext CreateSqliteInMemoryContext(SqliteConnection connection)
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .Options;

            var ctx = new ApplicationDbContext(options);
            ctx.Database.EnsureCreated();
            return ctx;
        }

        // A minimal no-op IAttachmentStore for repository construction (implements full interface)
        private class NoopAttachmentStore : IAttachmentStore
        {
            public AttachmentMetadata Add(string id, string fileName, string contentType, string relativePath, long size, Guid? sessionId)
            {
                return new AttachmentMetadata(id, fileName, contentType, relativePath, size, sessionId);
            }

            public Task DeleteAttachmentAsync(string id) => Task.CompletedTask;

            public AttachmentMetadata? Get(string id) => null;

            public IEnumerable<AttachmentMetadata> List() => Enumerable.Empty<AttachmentMetadata>();

            public bool Remove(string id) => false;

            public Task<AttachmentMetadata> SaveAttachmentAsync(string base64Data, string fileName, string contentType, Guid? sessionId)
            {
                // Create a deterministic metadata for tests
                var id = Guid.NewGuid().ToString();
                var meta = new AttachmentMetadata(id, fileName, contentType, $"attachments/{id}", 0, sessionId);
                return Task.FromResult(meta);
            }

            public Task<byte[]?> ReadAllBytesAsync(string id) => Task.FromResult<byte[]?>(null);
        }

        [Fact]
        public async Task AppendMessageAsync_IsIdempotent_WhenSameIdInsertedTwice()
        {
            // Arrange: use a shared in-memory SQLite connection (preserves DB across contexts)
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            try
            {
                using var ctx = CreateSqliteInMemoryContext(connection);

                // Create a session row required by AppendMessageAsync
                var session = new SessionEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "test",
                    CreatedUtc = DateTime.UtcNow
                };
                ctx.Sessions.Add(session);
                await ctx.SaveChangesAsync();

                var repo = new EfSessionRepository(ctx, new NoopAttachmentStore(), null!, NullLogger<EfSessionRepository>.Instance);

                var msgId = Guid.NewGuid();

                var serverMessage = new ServerMessage
                {
                    Id = msgId,
                    SessionId = session.Id,
                    SemanticRole = "User",
                    CreatedUtc = DateTime.UtcNow
                };
                serverMessage.Contents.Add(new ServerMessageContentPart("hello", null, null));

                // Act: append message the first time (should insert)
                var first = await repo.AppendMessageAsync(session.Id, serverMessage);
                // append message the second time with same Id (should be a no-op and not throw)
                var second = await repo.AppendMessageAsync(session.Id, serverMessage);

                // Assert: both calls succeeded and only a single Messages row exists with that Id
                Assert.True(first);
                Assert.True(second);

                var messagesCount = await ctx.Messages.CountAsync(m => m.Id == msgId);
                Assert.Equal(1, messagesCount);

                // Also assert a single MessagePart exists linked to that message
                var partsCount = await ctx.MessageParts.CountAsync(p => p.MessageId == msgId);
                Assert.Equal(1, partsCount);
            }
            finally
            {
                await connection.CloseAsync();
            }
        }

        [Fact]
        public async Task AppendMessageAsync_AllowsDifferentMessages_WithDifferentIds()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            try
            {
                using var ctx = CreateSqliteInMemoryContext(connection);

                var session = new SessionEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "test2",
                    CreatedUtc = DateTime.UtcNow
                };
                ctx.Sessions.Add(session);
                await ctx.SaveChangesAsync();

                var repo = new EfSessionRepository(ctx, new NoopAttachmentStore(), null!, NullLogger<EfSessionRepository>.Instance);

                var m1 = new ServerMessage
                {
                    Id = Guid.NewGuid(),
                    SessionId = session.Id,
                    SemanticRole = "User",
                    CreatedUtc = DateTime.UtcNow
                };
                m1.Contents.Add(new ServerMessageContentPart("one", null, null));

                var m2 = new ServerMessage
                {
                    Id = Guid.NewGuid(),
                    SessionId = session.Id,
                    SemanticRole = "Assistant",
                    CreatedUtc = DateTime.UtcNow
                };
                m2.Contents.Add(new ServerMessageContentPart("two", null, null));

                var r1 = await repo.AppendMessageAsync(session.Id, m1);
                var r2 = await repo.AppendMessageAsync(session.Id, m2);

                Assert.True(r1);
                Assert.True(r2);

                var total = await ctx.Messages.CountAsync(m => m.SessionId == session.Id);
                Assert.Equal(2, total);
            }
            finally
            {
                await connection.CloseAsync();
            }
        }
    }
}
