using Xunit;
using SovereignWorkshop.Librarian.Utils;

namespace SovereignWorkshop.Tests.Librarian
{
    public class LibrarianGeneralHelpersTests
    {
        [Theory]
        [InlineData("accept", true)]
        [InlineData("Accept", true)]
        [InlineData("  ACCEPT  ", true)]
        [InlineData("reject", true)]
        [InlineData("merge", true)]
        [InlineData("append", true)]
        [InlineData("pending", false)]
        [InlineData("needs_human_review", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("unknownstate", false)]
        public void IsFinalDecision_ReturnsExpected_ForVariousInputs(string? input, bool expected)
        {
            var result = LibrarianGeneralHelpers.IsFinalDecision(input);
            Assert.Equal(expected, result);
        }
    }
}