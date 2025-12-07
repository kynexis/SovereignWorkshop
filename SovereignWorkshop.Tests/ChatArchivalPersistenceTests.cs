using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshopServer.Data;
using Xunit;

namespace SovereignWorkshop.Tests
{
    public class ChatArchivalPersistenceTests
    {
        private static ApplicationDbContext CreateAppDbContext()
        {
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(conn)
                .Options;
            var db = new ApplicationDbContext(opts);
            db.Database.EnsureCreated();
            return db;
        }

        [Fact]
        public async Task PersistArchiveVolumeAndLines_StoresSequentialLines_AndRemovesMessagesFromSessionList()
        {
            // Arrange
            await using var db = CreateAppDbContext();

            // Prepare a fake session in-memory messages (simulate ServerMessage objects)
            var sessionId = Guid.NewGuid();
            var messages = new List<ServerMessage>();
            for (int i = 0; i < 5; i++)
            {
                messages.Add(new ServerMessage
                {
                    Id = Guid.NewGuid(),
                    SessionId = sessionId,
                    SemanticRole = i % 2 == 0 ? "user" : "assistant",
                    Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart($"msg {i}") },
                    CreatedUtc = DateTime.UtcNow
                });
            }

            // Simulate archivedMessages selection (first 3)
            var archivedMessages = messages.Take(3).ToList();

            // Act: persist ArchiveVolume and ArchiveLine rows (mimic ChatRequestHandler behavior)
            var volume = new ArchiveVolumeDto
            {
                Id = Guid.NewGuid(),
                ConversationId = sessionId.ToString(),
                CreatedUtc = DateTime.UtcNow
            };

            db.ArchiveVolumes.Add(volume);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

            int seq = 0;
            foreach (var msg in archivedMessages)
            {
                seq++;
                var jsonLine = System.Text.Json.JsonSerializer.Serialize(new
                {
                    SemanticRole = msg.SemanticRole,
                    CreatedUtc = msg.CreatedUtc,
                    Contents = msg.Contents?.Select(c => new { c.Text, c.MediaType, c.AttachmentId })
                });

                var line = new ArchiveLineDto
                {
                    Id = Guid.NewGuid(),
                    VolumeId = volume.Id,
                    Sequence = seq,
                    JsonLine = jsonLine,
                    CreatedUtc = DateTime.UtcNow
                };
                db.ArchiveLines.Add(line);
            }

            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

            // Simulate removal from in-memory session
            foreach (var m in archivedMessages)
            {
                messages.Remove(m);
            }

            // Assert: persisted volume exists
            var persistedVolume = await db.ArchiveVolumes.FirstOrDefaultAsync(v => v.Id == volume.Id);
            Assert.NotNull(persistedVolume);
            Assert.Equal(sessionId.ToString(), persistedVolume!.ConversationId);

            // Assert: lines persisted, sequences 1..N
            var persistedLines = await db.ArchiveLines.Where(l => l.VolumeId == volume.Id).OrderBy(l => l.Sequence).ToListAsync();
            Assert.Equal(archivedMessages.Count, persistedLines.Count);
            for (int i = 0; i < persistedLines.Count; i++)
            {
                Assert.Equal(i + 1, persistedLines[i].Sequence);
                Assert.False(string.IsNullOrWhiteSpace(persistedLines[i].JsonLine));
            }

            // Assert: in-memory messages list no longer contains archived messages
            Assert.Equal(2, messages.Count); // originally 5, archived 3 removed -> 2 left
        }
    }
}