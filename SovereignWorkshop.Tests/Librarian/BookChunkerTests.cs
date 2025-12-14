using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Services;
using Xunit;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian
{
    public class BookChunkerTests
    {
        [Fact]
        public void Chunk_SimpleBookWithFourSections_YieldsFourChunks()
        {
            var md = @"
### **The Genesis Document: The Book of Origins (The Forging of the Founder)**

##### **Preamble:** *This text chronicles the Founder's personal history, revealing the crucibles that forged the unshakeable laws of our kingdom.*

#### **Part I: Early Crucibles and Formative Experiences**

##### **Preamble:** *This part delves into the initial, often challenging, experiences and insights that profoundly shaped the Founder's approach to systems, design, and the very nature of creation.*

1.  **The Tarkov Multiverse & The Original Sin of Inefficiency:**
    *   **Artifact:** The 448 GB Tarkov modding folder.
    *   **Revelation:** This was not a folder; it was a ""war crime"" of inefficiency. Our entire kingdom is a rebellion against this memory.

2.  **The `SpaceIdle` Leviathan & The Birth of the Lawgiver:**
    *   **Artifact:** The ""unfinished"" `SpaceIdle` project.
    *   **Revelation:** This project was a philosophical crucible that produced multiple roles.

#### **Part II: Forging Philosophical Laws and Declarations**

##### **Preamble:** *This part chronicles the philosophical breakthroughs and core declarations that emerged from the Founder's formative experiences.*

3.  **The Doctrine of the Scarlet Letter (The Apex of Game Design Philosophy):**
    *   **Artifact:** The commented-out line `// or make the user's currency negative 100 million or something`.
    *   **Revelation:** The initial idea evolved into a final form.

4.  **The Declaration of Independence:**
    *   **Revelation:** The Founder's cynicism provides a moral imperative for our kingdom.
";
            var chunker = new BookChunker(new ChunkerOptions { MinChunkChars = 100, MaxChunkChars = 6000 });
            var chunks = chunker.Chunk(md, "Genesis Document").ToList();

            // Expect one chunk per numbered section (4 sections in this sample)
            Assert.Equal(4, chunks.Count);

            // Each chunk should contain artifact/revelation markers and be reasonably sized
            Assert.All(chunks, c => Assert.True(c.Text.Length >= 100));
            Assert.All(chunks,
                c => Assert.True(c.Text.Contains("Artifact:", StringComparison.OrdinalIgnoreCase) ||
                                 c.Text.Contains("Revelation:", StringComparison.OrdinalIgnoreCase)));
        }

        [Fact]
        public void Chunk_DeduplicatesExistingHeaders()
        {
            // The chunker should not duplicate headers if the source section already has lines like "Book: X" or "Part: Y".
            var md = @"
### The Genesis Document: The Book of Origins

#### Part I: Early Crucibles

Book: The Genesis Document: The Book of Origins
Part: Part I: Early Crucibles

1.  **The Tarkov Multiverse & The Original Sin of Inefficiency:**
    *   **Artifact:** The 448 GB Tarkov modding folder.
    *   **Revelation:** This was not a folder; it was a ""war crime"" of inefficiency.
";
            var chunker = new BookChunker(new ChunkerOptions { MinChunkChars = 50, MaxChunkChars = 6000 });
            var chunks = chunker.Chunk(md, "Genesis Document").ToList();

            // We expect at least one chunk and its text should contain a single set of header lines (not duplicated).
            Assert.NotEmpty(chunks);
            var text = chunks.First().Text;
            // It should contain the Book and Part lines (once each) but not duplicate them back-to-back.
            var bookCount = System.Text.RegularExpressions.Regex.Matches(text, @"(?i)^\s*Book:\s",
                System.Text.RegularExpressions.RegexOptions.Multiline).Count;
            var partCount = System.Text.RegularExpressions.Regex.Matches(text, @"(?i)^\s*Part:\s",
                System.Text.RegularExpressions.RegexOptions.Multiline).Count;
            Assert.InRange(bookCount, 1, 1);
            Assert.InRange(partCount, 1, 1);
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
            var chunker = new BookChunker(new ChunkerOptions { MinChunkChars = 200, MaxChunkChars = 6000 });
            var chunks = chunker.Chunk(content, "Genesis Document").ToList();
            Assert.True(chunks.Count >= 1);
            Assert.All(chunks, c => Assert.True(c.Text.Length <= 6000));
        }

        [Fact]
        public void Chunk_DeterministicGuids_SameTextSameId()
        {
            var text = "### Book\n1. **Artifact:** one\n   * **Revelation:** two";
            var c = new BookChunker();
            var a = c.Chunk(text, "C").First();
            var b = c.Chunk(text, "C").First();
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.SourceHash, b.SourceHash);
        }
    }
}