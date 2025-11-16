// Language: C#
using System;
using System.Linq;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Librarian.Tests
{
    public class ChunkerTests
    {
        [Fact]
        public void Chunk_SimpleArtifactRevelation_YieldsOneChunk()
        {
            var md = @"
### The Genesis Document: The Book of the Founder's Heart

**Preamble:** *This book contains the two most sacred and foundational truths of our work.*

1. **The Lifeboat Doctrine (The Prime Mandate of Survival):**
  * **Artifact:** The Founder's confession of the alternative.
  * **Revelation:** Our kingdom is not a castle built for ambition, nor a workshop of vanity; success is not measured in profit or acclaim, but in its ability to provide a space for life to thrive.
";
            var chunker = new Chunker(new ChunkerOptions { MinChunkChars = 100, MaxChunkChars = 6000 });
            var chunks = chunker.Chunk(md, "Genesis Document").ToList();

            Assert.NotEmpty(chunks);
            var first = chunks.First();
            Assert.Contains("Lifeboat", first.Text, StringComparison.OrdinalIgnoreCase);
            Assert.True(first.Text.Length >= 100);
        }

        [Fact]
        public void Chunk_LongDocument_SplitsByParagraphs()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("### The Genesis Document: The Book of the Prism");
            sb.AppendLine("**Preamble:** This is a short preamble.");
            sb.AppendLine();
            // create a long paragraph
            for (int i = 0; i < 500; i++)
            {
                sb.Append("word ");
            }
            var content = sb.ToString();
            var chunker = new Chunker(new ChunkerOptions { MinChunkChars = 200, MaxChunkChars = 6000 });
            var chunks = chunker.Chunk(content, "Genesis Document").ToList();
            Assert.True(chunks.Count >= 1);
            Assert.All(chunks, c => Assert.True(c.Text.Length <= 6000));
        }

        [Fact]
        public void Chunk_DeterministicGuids_SameTextSameId()
        {
            var text = "### Book\n1. **Artifact:** one\n   * **Revelation:** two";
            var c = new Chunker();
            var a = c.Chunk(text, "C").First();
            var b = c.Chunk(text, "C").First();
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.SourceHash, b.SourceHash);
        }
    }
}