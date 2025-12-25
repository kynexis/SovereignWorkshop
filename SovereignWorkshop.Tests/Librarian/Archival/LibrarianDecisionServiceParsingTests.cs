using System;
using System.Reflection;
using System.Text.Json;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Archival
{
    public class LibrarianDecisionServiceParsingTests
    {
        private static MethodInfo GetTryParseMethod()
        {
            // Locate the private static TryParseFinalJsonObject method on LibrarianDecisionService
            var t = typeof(LibrarianDecisionService);
            var m = t.GetMethod("TryParseFinalJsonObject", BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null)
                throw new InvalidOperationException("Could not find TryParseFinalJsonObject via reflection.");
            return m;
        }

        [Fact]
        public void Parse_ChoicesEnvelope_ExtractsInnerJson()
        {
            // Build an envelope where choices[0].text contains the JSON as a string value (escaped)
            var innerJson =
                @"{""thought_process"":""tp"",""decision_output"":{""decision"":""Reject"",""reasoning"":""duplicate""}}";
            // emulate a response where choices[0].text is a JSON-string (escaped)
            var envelope = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new { text = innerJson }
                },
                model = "test"
            });

            var m = GetTryParseMethod();
            var rawResult = m.Invoke(null, [envelope]);
            var parsed = ((bool found, string decision, string reasoning, string thought, string raw))(rawResult ?? string.Empty);

            Assert.True(parsed.found);
            Assert.Equal("Reject", parsed.decision);
            Assert.Equal("duplicate", parsed.reasoning);
            Assert.Equal("tp", parsed.thought);
        }

        [Fact]
        public void Parse_MessyModelOutput_PicksLastJsonObject()
        {
            var messy =
                "Some extra preface text\n{ \"foo\": 1 }\nMore text\n{\"thought_process\":\"X\",\"decision_output\":{\"decision\":\"Append\",\"reasoning\":\"continues\"}}\nTrailing notes";
            var m = GetTryParseMethod();
            var rawResult = m.Invoke(null, [messy]);
            var parsed = ((bool found, string decision, string reasoning, string thought, string raw))(rawResult ?? string.Empty);

            Assert.True(parsed.found);
            Assert.Equal("Append", parsed.decision);
            Assert.Equal("continues", parsed.reasoning);
            Assert.Equal("X", parsed.thought);
        }

        [Fact]
        public void Parse_WrappedMarkers_ExtractsBetweenBeginEnd()
        {
            var inner =
                "{\"thought_process\":\"M\",\"decision_output\":{\"decision\":\"Accept\",\"reasoning\":\"marker test\"}}";
            var wrapped = "noise before\nBEGIN_DECISION\n" + inner + "\nEND_DECISION\nnoise after";
            var m = GetTryParseMethod();
            var rawResult = m.Invoke(null, [wrapped]);
            var parsed = ((bool found, string decision, string reasoning, string thought, string raw))(rawResult ?? string.Empty);

            Assert.True(parsed.found);
            Assert.Equal("Accept", parsed.decision);
            Assert.Equal("marker test", parsed.reasoning);
            Assert.Equal("M", parsed.thought);
        }
    }
}