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
    }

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

        public IEnumerable<ChunkCandidate> Chunk(string canonicalText, string collectionName = "Default", Guid? bookId = null, Guid? partId = null)
        {
            if (string.IsNullOrWhiteSpace(canonicalText)) yield break;

            var doc = Markdown.Parse(canonicalText, _pipeline);

            // Partition by book headings and then parts/sections
            var books = SplitByBook(doc);
            foreach (var bookChunk in books)
            {
                var bookTitle = bookChunk.Title ?? collectionName;
                var parts = SplitByPart(bookChunk.Blocks);
                int partSeq = 0;
                foreach (var part in parts)
                {
                    partSeq++;
                    var sections = SplitBySection(part.Blocks);
                    int sectionSeq = 0;
                    foreach (var section in sections)
                    {
                        sectionSeq++;
                        // For each section, produce a chunk text that includes a header + the section content
                        var header = MakeHeader(bookTitle, part.Title, section.Title);
                        var body = RenderBlocksToText(section.Blocks);
                        // Defensive: if the body begins with the section title (duplicated), remove the leading line
                        if (!string.IsNullOrWhiteSpace(section.Title))
                        {
                            var normalizedSectionTitle = section.Title.Trim();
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

                        // If the chunk is too large, split on paragraphs
                        var chunkTexts = SplitIfTooLarge(text, _opts.MaxChunkChars, _opts.MinChunkChars);

                        int seq = 0;
                        foreach (var ct in chunkTexts)
                        {
                            seq++;
                            var candidate = new ChunkCandidate
                            {
                                Text = ct,
                                Title = section.Title ?? part.Title ?? bookTitle ?? "Untitled",
                                ChunkType = section.DetectedType ?? "Revelation",
                                SequenceInParent = sectionSeq * 1000 + seq, // coarse ordering
                                CollectionName = collectionName
                            };
                            candidate.SourceHash = ComputeSha256Hex(candidate.Text);
                            candidate.Id = GuidFromSha256(candidate.SourceHash);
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
                    case HeadingBlock hb:
                        sb.AppendLine(new string('#', hb.Level) + " " + RenderInlineToText(hb.Inline));
                        sb.AppendLine();
                        break;
                    default:
                        // Generic fallback: try block.ToString()
                        sb.AppendLine(b.ToString());
                        sb.AppendLine();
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
                    case EmphasisInline ei:
                        sb.Append(RenderInlineToText(ei));
                        break;
                    case LinkInline li:
                        sb.Append(li.FirstChild?.ToString() ?? li.Url);
                        break;
                    default:
                        sb.Append(child.ToString());
                        break;
                }
            }
            return sb.ToString();
        }

        private static List<(string? Title, IEnumerable<Block> Blocks, string? DetectedType)> SplitByPart(IEnumerable<Block> docBlocks)
        {
            // Find H4 or H3 headings that look like Part markers. If none, return whole doc as one part
            var parts = new List<(string? Title, IEnumerable<Block> Blocks, string? DetectedType)>();
            var current = new List<Block>();
            string? currentTitle = null;

            foreach (var block in docBlocks)
            {
                if (block is HeadingBlock hb && (hb.Level == 4 || hb.Level == 3) && hb.Inline != null)
                {
                    // flush previous
                    if (current.Count > 0)
                    {
                        parts.Add((currentTitle, current.ToList(), null));
                    }
                    current.Clear();
                    currentTitle = RenderInlineToText(hb.Inline);
                }
                else
                {
                    current.Add(block);
                }
            }

            if (current.Count > 0 || parts.Count == 0)
            {
                parts.Add((currentTitle, current.ToList(), null));
            }

            return parts;
        }

        private static List<(string? Title, IEnumerable<Block> Blocks, string? DetectedType)> SplitBySection(IEnumerable<Block> partBlocks)
        {
            // We consider numbered lists as sections OR headings H5/H4 etc.
            var sections = new List<(string? Title, IEnumerable<Block> Blocks, string? DetectedType)>();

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

                    // Try to detect labels like "**Artifact:**" or "**Revelation:**" inside the first inline
                    if (blocks.FirstOrDefault() is ParagraphBlock pb && pb.Inline != null)
                    {
                        var txt = RenderInlineToText(pb.Inline);
                        // look for Artifact: or Revelation:
                        if (txt.IndexOf("Artifact:", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            detectedType = "Artifact";
                        }
                        else if (txt.IndexOf("Revelation:", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            detectedType = "Revelation";
                        }

                        header = txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    }

                    sections.Add((header, blocks, detectedType ?? "Revelation"));
                }

                return sections;
            }

            // Fallback: split by headings (level 5/4)
            var current = new List<Block>();
            string? currTitle = null;
            foreach (var b in partBlocks)
            {
                if (b is HeadingBlock hb && (hb.Level >= 4 && hb.Level <= 5))
                {
                    if (current.Count > 0)
                    {
                        sections.Add((currTitle, current.ToList(), null));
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
                sections.Add((currTitle, current.ToList(), null));
            }

            // If still empty, create a single section for the whole part
            if (sections.Count == 0)
            {
                sections.Add((null, partBlocks.ToList(), null));
            }

            return sections;
        }

        private static List<(string Title, IEnumerable<Block> Blocks)> SplitByBook(MarkdownDocument doc)
        {
            // Identify H3 headings that include "Book" or "Genesis Document" as book separators
            var books = new List<(string Title, IEnumerable<Block> Blocks)>();

            var enumerated = doc.ToList();
            var current = new List<Block>();
            string currentTitle = "Default Book";

            foreach (var block in enumerated)
            {
                if (block is HeadingBlock hb && hb.Level == 3)
                {
                    // heuristic: treat as book boundary
                    if (current.Count > 0)
                    {
                        books.Add((currentTitle, current.ToList()));
                        current.Clear();
                    }
                    currentTitle = RenderInlineToText(hb.Inline).Trim();
                    continue;
                }

                current.Add(block);
            }

            if (current.Count > 0)
            {
                books.Add((currentTitle, current.ToList()));
            }

            // Map to the simplified tuple type expected by upstream
            return books.Select(b => (b.Title, b.Blocks)).ToList();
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