using System;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Repositories;
using Xunit;
using SovereignWorkshop.Librarian.Repositories;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Archival
{
    public class ArchivalDecisionHelpersTests
    {
        [Fact]
        public void SerializeThenTryParse_RoundTripsSuccessfully()
        {
            var details = new DecisionDetails
            {
                DecidedBy = "Layer1:Accept",
                Model = "qwen-test",
                MaxRelevance = 0.1234,
                TimestampUtc = DateTime.UtcNow
            };

            var json = ArchivalDecisionHelpers.SerializeDetails(details);
            Assert.False(string.IsNullOrWhiteSpace(json));

            var parsed = ArchivalDecisionHelpers.TryParseDetails(json);
            Assert.NotNull(parsed);
            Assert.Equal(details.DecidedBy, parsed!.DecidedBy);
            Assert.Equal(details.Model, parsed.Model);
            Assert.True(parsed.MaxRelevance.HasValue && Math.Abs(parsed.MaxRelevance.Value - details.MaxRelevance!.Value) < 0.00001);
            Assert.NotNull(parsed.TimestampUtc);
        }

        [Fact]
        public void TryParseDetails_NullOrWhitespace_ReturnsNull()
        {
            Assert.Null(ArchivalDecisionHelpers.TryParseDetails(null));
            Assert.Null(ArchivalDecisionHelpers.TryParseDetails(string.Empty));
            Assert.Null(ArchivalDecisionHelpers.TryParseDetails("   "));
        }

        [Fact]
        public void TryParseDetails_InvalidJson_ReturnsNull()
        {
            var invalid = "{ not valid json ";
            var parsed = ArchivalDecisionHelpers.TryParseDetails(invalid);
            Assert.Null(parsed);
        }
    }
}