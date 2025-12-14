using System;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using Xunit;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Repositories;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Archival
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
                Decision = parsedDecision,
                Reason = parsedReasoning,
                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails { DecidedBy = "Layer2:Librarian", Model = "qwen-test", TimestampUtc = DateTime.UtcNow }),
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                ReviewedBy = null
            };

            // Assert entity fields map to expected DB columns (properties)
            Assert.Equal(parsedDecision, entity.Decision);
            Assert.Equal(parsedReasoning, entity.Reason);
            Assert.False(string.IsNullOrWhiteSpace(entity.DetailsJson));
            Assert.Equal(revId, entity.RevelationItemId);
            Assert.True(entity.CreatedUtc <= DateTime.UtcNow && entity.CreatedUtc > DateTime.UtcNow.AddMinutes(-5));
        }

        [Fact]
        public void ArchivalDecisionDto_CanBeConstructedFromEntity_AndSummaryIsAvailable()
        {
            var entity = new ArchivalDecision
            {
                Id = Guid.NewGuid(),
                RevelationItemId = Guid.NewGuid(),
                Decision = "Merge",
                Reason = "Combines two similar ideas",
                DetailsJson = ArchivalDecisionHelpers.SerializeDetails(new DecisionDetails { DecidedBy = "Layer1:Merge", MaxRelevance = 0.1234 }),
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                ReviewedBy = "tester"
            };
            
            var dto = entity.ToDto();

            Assert.Equal(entity.Id, dto.Id);
            Assert.Equal(entity.RevelationItemId, dto.RevelationItemId);
            Assert.Equal("Merge", dto.Decision);
            Assert.Equal("tester", dto.ReviewedBy);
            Assert.NotNull(dto.DetailsSummary);
            Assert.True(dto.DetailsSummary.Length <= 404); // 400 + "..."

            // Parsed details should be available and match the typed fields
            Assert.NotNull(dto.ParsedDetails);
            Assert.Equal("Layer1:Merge", dto.ParsedDetails!.DecidedBy);
            Assert.True(dto.ParsedDetails.MaxRelevance.HasValue &&
                        Math.Abs(dto.ParsedDetails.MaxRelevance.Value - 0.1234) < 0.0001);
        }
    }
}