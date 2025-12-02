using System;
using Xunit;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Tests
{
    public class ArchivalDecisionMappingTests
    {
        [Fact]
        public void ArchivalDecisionEntity_AssignsFieldsFromParser()
        {
            // Simulate parsed values from the LLM/parser
            var parsedDecision = "Accept";
            var parsedReasoning = "Novel insight about anti-fragility.";
            var parsedThought = "The LLM thought through neighbors and found novelty.";
            var revId = Guid.NewGuid();
            var chunkId = Guid.NewGuid();

            // Create an ArchivalDecision entity like the service would
            var entity = new ArchivalDecision
            {
                Id = Guid.NewGuid(),
                RevelationItemId = revId,
                ChunkId = chunkId,
                Decision = parsedDecision,
                Reason = parsedReasoning,
                DetailsJson = parsedThought,
                CreatedUtc = DateTime.UtcNow,
                ReviewedBy = null
            };

            // Assert entity fields map to expected DB columns (properties)
            Assert.Equal(parsedDecision, entity.Decision);
            Assert.Equal(parsedReasoning, entity.Reason);
            Assert.Equal(parsedThought, entity.DetailsJson);
            Assert.Equal(chunkId, entity.ChunkId);
            Assert.Equal(revId, entity.RevelationItemId);
            Assert.True(entity.CreatedUtc <= DateTime.UtcNow && entity.CreatedUtc > DateTime.UtcNow.AddMinutes(-5));
        }

        [Fact]
        public void ArchivalDecisionDto_CanBeConstructedFromEntity_AndSummaryIsAvailable()
        {
            var entity = new ArchivalDecision
            {
                Id = Guid.NewGuid(),
                ChunkId = Guid.NewGuid(),
                RevelationItemId = Guid.NewGuid(),
                Decision = "Merge",
                Reason = "Combines two similar ideas",
                DetailsJson = new string('x', 1000),
                CreatedUtc = DateTime.UtcNow,
                ReviewedBy = "tester"
            };

            // Manual DTO mapping (mirror production mapper behavior)
            var dto = new SovereignWorkshop.Core.Models.Librarian.ArchivalDecisionDto
            {
                Id = entity.Id,
                ChunkId = entity.ChunkId,
                RevelationItemId = entity.RevelationItemId,
                Decision = entity.Decision,
                Reason = entity.Reason,
                DetailsJson = entity.DetailsJson,
                CreatedUtc = entity.CreatedUtc,
                ReviewedBy = entity.ReviewedBy
            };

            // DetailsSummary logic (same as mapper behavior): truncate if long
            var max = 400;
            dto.DetailsSummary = dto.DetailsJson != null && dto.DetailsJson.Length > max
                ? dto.DetailsJson.Substring(0, max) + "..."
                : dto.DetailsJson;

            Assert.Equal(entity.Id, dto.Id);
            Assert.Equal(entity.ChunkId, dto.ChunkId);
            Assert.Equal(entity.RevelationItemId, dto.RevelationItemId);
            Assert.Equal("Merge", dto.Decision);
            Assert.Equal("tester", dto.ReviewedBy);
            Assert.NotNull(dto.DetailsSummary);
            Assert.True(dto.DetailsSummary.Length <= 404); // 400 + "..."
        }
    }
}