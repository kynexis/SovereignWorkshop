using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Tests.Factories;
using Xunit;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Tests.Factories;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian
{
    public class LibrarianIntakeTests
    {
        private const string BookJson =
            "{\"bookTitle\":\"Test Book\",\"bookPreamble\":\"Preamble\",\"parts\":[{\"partTitle\":\"Part 1\",\"partPreamble\":\"p\",\"sections\":[{\"title\":\"S1\",\"artifact\":\"A\",\"revelation\":\"R\"}]}]}";

        private static string BuildEnvelopeWithRawText(string innerJson) => $"{{ \"choices\": [ {{ \"text\": {innerJson} , \"index\": 0 }} ] }}";

        private static string BuildEnvelopeWithEscapedText(string innerJson)
        {
            var escaped = System.Text.Json.JsonSerializer.Serialize(innerJson);
            return $"{{ \"choices\": [ {{ \"text\": {escaped} , \"index\": 0 }} ] }}";
        }
        
        [Fact]
        public async Task Intake_ParsesEnvelopeWithRawText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithRawText(BookJson);
            var intakeReq = new IntakeRequest { SummaryCandidate = envelope };
            var controller = LibrarianControllerFactory.Create(out _, out _, out var db);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert
            Assert.IsAssignableFrom<AcceptedResult>(result);

            var rev = await db.RevelationItems.FirstOrDefaultAsync();
            Assert.NotNull(rev);
            Assert.Contains("Book: Test Book", rev.CanonicalText);
            Assert.Contains("Part: Part 1", rev.CanonicalText);
            Assert.Contains("## S1", rev.CanonicalText);

            var chunk = await db.Chunks.FirstOrDefaultAsync();
            Assert.NotNull(chunk);
            Assert.Equal("Genesis-Memory-Core", chunk.CollectionName);
            Assert.Equal("S1", chunk.Title);
            Assert.Equal(rev.CanonicalText, chunk.Text);
        }

        [Fact]
        public async Task Intake_ParsesEnvelopeWithEscapedText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithEscapedText(BookJson);
            var intakeReq = new IntakeRequest { SummaryCandidate = envelope };
            var controller = LibrarianControllerFactory.Create(out _, out _, out var db);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert
            Assert.IsAssignableFrom<AcceptedResult>(result);
            
            var rev = await db.RevelationItems.FirstOrDefaultAsync();
            Assert.NotNull(rev);
            Assert.Contains("Book: Test Book", rev.CanonicalText);
            Assert.Contains("Part: Part 1", rev.CanonicalText);
            Assert.Contains("## S1", rev.CanonicalText);

            var chunk = await db.Chunks.FirstOrDefaultAsync();
            Assert.NotNull(chunk);
            Assert.Equal("Genesis-Memory-Core", chunk.CollectionName);
            Assert.Equal("S1", chunk.Title);
            Assert.Equal(rev.CanonicalText, chunk.Text);
        }
    }
}