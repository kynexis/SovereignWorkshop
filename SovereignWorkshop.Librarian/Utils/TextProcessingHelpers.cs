using System.Collections.Generic;
using System.Linq;

namespace SovereignWorkshop.Librarian.Utils;

/// <summary>
/// Provides helper methods for text processing, such as chunking.
/// </summary>
public static class TextProcessingHelpers
{
    /// <summary>
    /// A simple recursive character text splitter.
    /// Splits text by a series of separators, trying to find the largest chunks first.
    /// </summary>
    /// <param name="text">The text to split.</param>
    /// <param name="chunkSize">The maximum size of a chunk.</param>
    /// <param="chunkOverlap">The overlap between chunks.</param>
    /// <param name="separators">The separators to use for splitting.</param>
    /// <returns>A list of text chunks.</returns>
    public static List<string> RecursiveCharacterTextSplitter(string text, int chunkSize = 1024, int chunkOverlap = 100, string[]? separators = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new List<string>();
        }

        separators ??= new[] { "\n\n", "\n", " ", "" };

        var finalChunks = new List<string>();
        var separator = separators.Last();

        foreach (var s in separators)
        {
            if (s == "" || text.Contains(s))
            {
                separator = s;
                break;
            }
        }

        var splits = (separator == "") 
            ? text.Select(c => c.ToString()).ToList() 
            : text.Split(new[] { separator }, System.StringSplitOptions.None).ToList();

        var goodSplits = new List<string>();
        var currentChunk = "";

        foreach (var split in splits)
        {
            if (string.IsNullOrWhiteSpace(currentChunk))
            {
                currentChunk = split;
            }
            else if (currentChunk.Length + split.Length + (separator.Length) <= chunkSize)
            {
                currentChunk += separator + split;
            }
            else
            {
                goodSplits.Add(currentChunk);
                currentChunk = split;
            }
        }
        if (!string.IsNullOrWhiteSpace(currentChunk))
        {
            goodSplits.Add(currentChunk);
        }

        foreach (var chunk in goodSplits)
        {
            if (chunk.Length > chunkSize)
            {
                var newSeparators = separators.Skip(separators.ToList().IndexOf(separator) + 1).ToArray();
                if (!newSeparators.Any())
                {
                     // If we are at the last separator and the chunk is still too big, we have to split by character
                    for (int i = 0; i < chunk.Length; i += chunkSize - chunkOverlap)
                    {
                        finalChunks.Add(chunk.Substring(i, System.Math.Min(chunkSize, chunk.Length - i)));
                    }
                }
                else
                {
                    finalChunks.AddRange(RecursiveCharacterTextSplitter(chunk, chunkSize, chunkOverlap, newSeparators));
                }
            }
            else
            {
                finalChunks.Add(chunk);
            }
        }

        return finalChunks;
    }
}
