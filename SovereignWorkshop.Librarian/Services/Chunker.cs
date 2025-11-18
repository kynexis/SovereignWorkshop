using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace SovereignWorkshop.Librarian.Services
{
    public class ChunkCandidate
    {
        public Guid Id { get; set; }
        public string ChunkType { get; set; } = "Unknown";
        public string Title { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string SourceHash { get; set; } = string.Empty;
        public int SequenceInParent { get; set; } = 0;
        public string? CollectionName { get; set; }

        // preambles discovered during parsing. Populated only for the first candidate
        // of a book/part so callers can persist Book/Part preamble separately.
        public string? BookPreamble { get; set; }
        public string? PartPreamble { get; set; }
    }
    
    // Small, named record types to represent parse slices
    public record BookSlice(string Title, IEnumerable<Block> Blocks, string? Preamble);
    public record PartSlice(string? Title, IEnumerable<Block> Blocks, string? Preamble);
    public record SectionSlice(string? Title, IEnumerable<Block> Blocks, string? DetectedType);

    public class ChunkerOptions
    {
        public int MinChunkChars { get; set; } = 200;
        public int MaxChunkChars { get; set; } = 6000;
    }

    public interface IChunker
    {
        IEnumerable<ChunkCandidate> Chunk(string canonicalText, string collectionName = "Default", Guid? bookId = null, Guid? partId = null);
    }

    public class Chunker : IChunker
    {
        private readonly ChunkerOptions _opts;
        private readonly MarkdownPipeline _pipeline;

        public Chunker(ChunkerOptions? options = null)
        {
            _opts = options ?? new ChunkerOptions();
            // Use Markdig pipeline with commonly helpful extensions
            _pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
        }

        public IEnumerable<ChunkCandidate> Chunk(string canonicalText, string collectionName = "Default",
            Guid? bookId = null, Guid? partId = null)
        {
            if (string.IsNullOrWhiteSpace(canonicalText)) yield break;

            var doc = Markdown.Parse(canonicalText, _pipeline);
            
            // Ensure we never emit the same deterministic chunk id more than once
            // during a single chunking invocation (defensive against upstream duplication).
            var emittedIds = new HashSet<Guid>();

            // Partition by book headings and then parts/sections
            // Pass collectionName so SplitByBook can use it as the default book title when no H3 headings are present.
            var books = SplitByBook(doc, collectionName);
            foreach (var bookSlice in books)
            {
                var bookTitle = bookSlice.Title ?? collectionName;
                var bookPreamble = bookSlice.Preamble;
                // bookPreamble is the optional H5 preamble immediately after the H3 book heading
                var parts = SplitByPart(bookSlice.Blocks); // returns List<PartSlice>
                int partSeq = 0;
                foreach (var partSlice in parts)
                {
                    partSeq++;
                    var partTitle = partSlice.Title;
                    var partBlocks = partSlice.Blocks;
                    var partPreamble = partSlice.Preamble;
                    // partPreamble is the optional H5 preamble immediately after the H4 part heading
                    var sections = SplitBySection(partBlocks);
                    int sectionSeq = 0;
                    foreach (var sectionSlice in sections)
                    {
                        sectionSeq++;
                        var sectionTitle = sectionSlice.Title;
                        var sectionBlocks = sectionSlice.Blocks;
                        var sectionDetectedType = sectionSlice.DetectedType;
                        // For each section, produce a chunk text that includes a header + the section content
                        var header = MakeHeader(bookTitle, partTitle, sectionTitle);
                        var body = RenderBlocksToText(sectionBlocks);

                        // If the body already begins with the same header lines (e.g. the source text
                        // already contained "Book: ...", "Part: ..." or "Section: ..."), avoid
                        // prefixing the header again to prevent duplicated header lines.
                        // Check by looking at the trimmed start of the body for any of the header tokens.
                        var bodyTrimmedStart = (body ?? string.Empty).TrimStart();
                        var headerWouldDuplicate =
                            (!string.IsNullOrWhiteSpace(bookTitle) && bodyTrimmedStart.StartsWith($"Book: {bookTitle}",
                                StringComparison.OrdinalIgnoreCase))
                            || (!string.IsNullOrWhiteSpace(partTitle) &&
                                bodyTrimmedStart.StartsWith($"Part: {partTitle}", StringComparison.OrdinalIgnoreCase))
                            || (!string.IsNullOrWhiteSpace(sectionTitle) &&
                                bodyTrimmedStart.StartsWith($"Section: {sectionTitle}",
                                    StringComparison.OrdinalIgnoreCase));
                        if (headerWouldDuplicate)
                        {
                            header = string.Empty;
                        }

                        // Defensive: if the body begins with the section title (duplicated), remove the leading line
                        if (!string.IsNullOrWhiteSpace(sectionTitle))
                        {
                            var normalizedSectionTitle = sectionTitle.Trim();
                            // take first non-empty line of body
                            var bodyLines = body.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                                .Select(l => l.Trim()).ToList();
                            if (bodyLines.Count > 0)
                            {
                                var firstLine = bodyLines[0];
                                // consider matches like "The Title:" or "The Title"
                                if (string.Equals(firstLine, normalizedSectionTitle, StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(firstLine.TrimEnd(':'), normalizedSectionTitle,
                                        StringComparison.OrdinalIgnoreCase))
                                {
                                    // drop the first line from the body
                                    body = string.Join("\n",
                                        bodyLines.Skip(1).Where(l => !string.IsNullOrWhiteSpace(l)));
                                }
                            }
                        }

                        var text = (header + (string.IsNullOrWhiteSpace(body) ? string.Empty : "\n\n" + body)).Trim();

                        // If text only contains the header lines (no body) — skip, do not emit a candidate.
                        // This prevents creating empty/meaningless chunks such as a chunk that is only "Book: X".
                        var bodyOnly = (string.IsNullOrWhiteSpace(body) || body.Trim().Length == 0);
                        if (bodyOnly)
                        {
                            // continue to next section (skip emitting any candidates for this section)
                            continue;
                        }

                        // If the chunk is too large, split on paragraphs
                        var chunkTexts = SplitIfTooLarge(text, _opts.MaxChunkChars, _opts.MinChunkChars);

                        int seq = 0;
                        foreach (var ct in chunkTexts)
                        {
                            seq++;

                            // Determine the candidate title:
                            // prefer explicit sectionTitle, then try to infer a header from the section body
                            // (useful for numbered list items), else fall back to partTitle/bookTitle.
                            string inferredTitle = sectionTitle ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(inferredTitle))
                            {
                                // try to get first non-empty line of the section body to act as a title
                                var firstLine = ct.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                                    .Select(l => l.Trim()).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                                if (!string.IsNullOrWhiteSpace(firstLine))
                                {
                                    // If the first line looks like "1. Title:" or "**Title:**", normalize out list markers
                                    inferredTitle =
                                        System.Text.RegularExpressions.Regex.Replace(firstLine, @"^\s*\d+[\.\)]\s*",
                                            "");
                                    // also remove strong/markdown markers like "**" or "`"
                                    inferredTitle = inferredTitle.Trim('*', '`', ' ');
                                }
                            }

                            var candidateTitle = !string.IsNullOrWhiteSpace(inferredTitle)
                                ? (inferredTitle.Length > 256 ? inferredTitle.Substring(0, 256) : inferredTitle)
                                : (sectionTitle ?? partTitle ?? bookTitle ?? "Untitled");

                            // Create a ChunkCandidate record
                            var candidate = new ChunkCandidate
                            {
                                Text = ct,
                                Title = candidateTitle,
                                ChunkType = sectionDetectedType ?? "Revelation",
                                SequenceInParent = sectionSeq * 1000 + seq, // coarse ordering
                                CollectionName = collectionName
                            };

                            // Attach preambles only for the first candidate in the part/book so callers can persist them.
                            if (seq == 1 && sectionSeq == 1)
                            {
                                candidate.BookPreamble =
                                    string.IsNullOrWhiteSpace(bookPreamble) ? null : bookPreamble.Trim();
                                candidate.PartPreamble =
                                    string.IsNullOrWhiteSpace(partPreamble) ? null : partPreamble.Trim();
                            }

                            candidate.SourceHash = ComputeSha256Hex(candidate.Text);
                            candidate.Id = GuidFromSha256(candidate.SourceHash);

                            // Skip duplicates emitted during this run (defensive)
                            if (emittedIds.Contains(candidate.Id))
                            {
                                continue;
                            }

                            emittedIds.Add(candidate.Id);
                            yield return candidate;
                        }
                    }
                }
            }
        }

        private static string MakeHeader(string bookTitle, string? partTitle, string? sectionTitle)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Book: {bookTitle}");
            if (!string.IsNullOrWhiteSpace(partTitle))
            {
                sb.AppendLine($"Part: {partTitle}");
            }
            if (!string.IsNullOrWhiteSpace(sectionTitle))
            {
                sb.AppendLine($"Section: {sectionTitle}");
            }
            return sb.ToString().Trim();
        }

        private static IEnumerable<string> SplitIfTooLarge(string text, int maxChars, int minChars)
        {
            if (string.IsNullOrWhiteSpace(text)) yield break;
            if (text.Length <= maxChars)
            {
                yield return text;
                yield break;
            }

            // Split by paragraph (double newlines)
            var paras = text.Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

            if (paras.Count == 0)
            {
                // fallback: hard split
                for (int i = 0; i < text.Length; i += maxChars)
                {
                    var len = Math.Min(maxChars, text.Length - i);
                    yield return text.Substring(i, len);
                }
                yield break;
            }

            var builder = new StringBuilder();
            foreach (var p in paras)
            {
                if (builder.Length + p.Length + 2 > maxChars)
                {
                    if (builder.Length >= minChars)
                    {
                        yield return builder.ToString().Trim();
                        builder.Clear();
                    }
                    else
                    {
                        // if builder is small, but p alone > maxChars, hard split p
                        if (p.Length > maxChars)
                        {
                            for (int i = 0; i < p.Length; i += maxChars)
                            {
                                var len = Math.Min(maxChars, p.Length - i);
                                yield return p.Substring(i, len).Trim();
                            }
                            continue;
                        }
                    }
                }

                if (builder.Length > 0) builder.Append("\n\n");
                builder.Append(p);
            }

            if (builder.Length > 0)
            {
                yield return builder.ToString().Trim();
            }
        }

        private static string RenderBlocksToText(IEnumerable<Block> blocks)
        {
            var sb = new StringBuilder();
            foreach (var b in blocks)
            {
                switch (b)
                {
                    case ParagraphBlock pb:
                        sb.AppendLine(RenderInlineToText(pb.Inline));
                        sb.AppendLine();
                        break;
                    case ListBlock lb:
                        foreach (ListItemBlock item in lb)
                        {
                            var itemText = RenderBlocksToText(item);
                            sb.AppendLine(itemText.Trim());
                        }
                        sb.AppendLine();
                        break;
                    case FencedCodeBlock fcb:
                        sb.AppendLine(fcb.Lines.ToString());
                        sb.AppendLine();
                        break;
                    case ThematicBreakBlock _:
                        // Horizontal rule / thematic break — ignore (don't emit Markdig class name)
                        break;
                    case HeadingBlock hb:
                        sb.AppendLine(new string('#', hb.Level) + " " + RenderInlineToText(hb.Inline));
                        sb.AppendLine();
                        break;
                    default:
                        // Generic fallback: ignore unknown block types to avoid injecting type names into text
                        // If needed in the future, handle other block kinds explicitly.
                        break;
                }
            }
            return sb.ToString().Trim();
        }

        private static string RenderInlineToText(ContainerInline? inline)
        {
            if (inline == null) return string.Empty;
            var sb = new StringBuilder();
            foreach (var child in inline)
            {
                switch (child)
                {
                    case LiteralInline li:
                        sb.Append(li.Content.ToString());
                        break;
                    case CodeInline ci:
                        // CodeInline has a Content property; render its text content (avoid ToString())
                        sb.Append(ci.Content.ToString());
                        break;
                    case EmphasisInline ei:
                        sb.Append(RenderInlineToText(ei));
                        break;
                    case LinkInline li:
                        sb.Append(li.FirstChild?.ToString() ?? li.Url);
                        break;
                    default:
                        // Fallback: append literal content where possible, otherwise skip to avoid type names.
                        if (child is LiteralInline lit)
                            sb.Append(lit.Content.ToString());
                        break;
                }
            }
            return sb.ToString();
        }

        // Return strongly-typed PartSlice list
        private static List<PartSlice> SplitByPart(IEnumerable<Block> docBlocks)
        {
            // Find H4 headings that look like Part markers. If none, return whole doc as one part.
            var parts = new List<PartSlice>();
            var current = new List<Block>();
            string? currentTitle = null;
            string? currentPreamble = null;

            foreach (var block in docBlocks)
            {
                if (block is HeadingBlock hb && hb.Level == 4 && hb.Inline != null)
                {
                    // flush previous
                    if (current.Count > 0)
                    {
                        parts.Add(new PartSlice(currentTitle, current.ToList(), currentPreamble));
                        current.Clear();
                    }

                    currentTitle = RenderInlineToText(hb.Inline);
                    currentPreamble = null;
                    continue;
                }

                // detect H5 as part preamble if it appears before any blocks in the part
                if (block is HeadingBlock hb5 && hb5.Level == 5)
                {
                    if (current.Count == 0 && !string.IsNullOrWhiteSpace(RenderInlineToText(hb5.Inline)))
                    {
                        currentPreamble = RenderInlineToText(hb5.Inline).Trim();
                        continue; // drop the H5 from blocks
                    }
                }

                current.Add(block);
            }

            if (current.Count > 0 || parts.Count == 0)
            {
                parts.Add(new PartSlice(currentTitle, current.ToList(), currentPreamble));
            }

            return parts;
        }

        // Return strongly-typed SectionSlice list
        private static List<SectionSlice> SplitBySection(IEnumerable<Block> partBlocks)
        {
            // We consider numbered lists as sections OR headings H5/H4 etc.
            var sections = new List<SectionSlice>();

            // Check for ordered lists at top-level
            var foundTopOrdered = partBlocks.OfType<ListBlock>().FirstOrDefault(lb => lb.IsOrdered);
            if (foundTopOrdered != null)
            {
                foreach (ListItemBlock item in foundTopOrdered)
                {
                    // Extract header-like first paragraph from item if present
                    var blocks = item.ToList();
                    string? header = null;
                    string? detectedType = null;

                    sections.Add(new SectionSlice(header, blocks, detectedType ?? "Revelation"));
                }

                return sections;
            }

            // Fallback: split by headings — only treat H5 (and H6) as section boundaries.
            // We intentionally do NOT split on H4 because H4 is used by SplitByPart as the Part boundary.
            var current = new List<Block>();
            string? currTitle = null;
            foreach (var b in partBlocks)
            {
                if (b is HeadingBlock hb && (hb.Level >= 5 && hb.Level <= 6))
                {
                    if (current.Count > 0)
                    {
                        sections.Add(new SectionSlice(currTitle, current.ToList(), null));
                        current.Clear();
                    }

                    currTitle = RenderInlineToText(hb.Inline);
                }
                else
                {
                    current.Add(b);
                }
            }

            if (current.Count > 0)
            {
                sections.Add(new SectionSlice(currTitle, current.ToList(), null));
            }

            // If still empty, create a single section for the whole part
            if (sections.Count == 0)
            {
                sections.Add(new SectionSlice(null, partBlocks.ToList(), null));
            }

            return sections;
        }

        // Return value includes optional Book preamble (H5) detected immediately after the H3 book heading.
        private static List<BookSlice> SplitByBook(MarkdownDocument doc, string defaultTitle)
        {
            // Identify H3 headings that include "Book" or "Genesis Document" as book separators
            // We return BookSlice records (Title, Blocks, Preamble)
            var books = new List<BookSlice>();

            var enumerated = doc.ToList();
            var current = new List<Block>();
            // Start with the provided defaultTitle so chunk headers use the incoming collection name when no H3 exists.
            string currentTitle = string.IsNullOrWhiteSpace(defaultTitle) ? "Default Book" : defaultTitle;
            string? currentPreamble = null;

            foreach (var block in enumerated)
            {
                if (block is HeadingBlock hb && hb.Level == 3)
                {
                    // heuristic: treat as book boundary
                    if (current.Count > 0)
                    {
                        books.Add(new BookSlice(currentTitle, current.ToList(), currentPreamble));
                        current.Clear();
                        currentPreamble = null;
                    }

                    currentTitle = RenderInlineToText(hb.Inline).Trim();
                    continue;
                }

                // If we see an H5 immediately after a book heading, treat it as the book preamble.
                if (block is HeadingBlock hb2 && hb2.Level == 5)
                {
                    // If we have not yet added any content for the current book, treat this as its preamble.
                    if (current.Count == 0 && !string.IsNullOrWhiteSpace(RenderInlineToText(hb2.Inline)))
                    {
                        currentPreamble = RenderInlineToText(hb2.Inline).Trim();
                        continue; // do not include this H5 as a regular block
                    }
                }

                current.Add(block);
            }

            if (current.Count > 0)
            {
                books.Add(new BookSlice(currentTitle, current.ToList(), currentPreamble));
            }

            return books;
        }

        private static string ComputeSha256Hex(string text)
        {
            using var sha = SHA256.Create();
            var bytes = Encoding.UTF8.GetBytes(text);
            var hash = sha.ComputeHash(bytes);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }

        private static Guid GuidFromSha256(string sha256Hex)
        {
            // Take first 16 bytes of the sha256 to create a deterministic Guid
            var bytes = new byte[16];
            for (int i = 0; i < 16; i++)
            {
                bytes[i] = Convert.ToByte(sha256Hex.Substring(i * 2, 2), 16);
            }

            return new Guid(bytes);
        }
    }
}