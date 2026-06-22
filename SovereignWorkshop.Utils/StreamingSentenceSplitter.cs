using System;
using System.Collections.Generic;
using System.Text;

namespace SovereignWorkshop.Server.Services.AudioProcessing;

public sealed class StreamingSentenceSplitter
{
    private readonly StringBuilder _buffer = new();
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "vs", "eg", "ie", "etc", "st"
    };

    private static readonly char[] Terminators = { '.', '!', '?', '\n' };

    public List<string> ProcessToken(string token)
    {
        _buffer.Append(token);
        var text = _buffer.ToString();
        var sentences = new List<string>();
        int lastSearchIndex = 0;

        while (true)
        {
            int terminatorIdx = text.IndexOfAny(Terminators, lastSearchIndex);
            if (terminatorIdx == -1)
            {
                break;
            }

            char term = text[terminatorIdx];
            bool isSentenceEnd = false;

            if (term == '\n')
            {
                isSentenceEnd = true;
            }
            else
            {
                // Verify if it is a true boundary (followed by whitespace or end of string)
                if (terminatorIdx + 1 == text.Length || char.IsWhiteSpace(text[terminatorIdx + 1]))
                {
                    // Check if the preceding word is an abbreviation
                    int wordStartIdx = terminatorIdx - 1;
                    while (wordStartIdx >= 0 && char.IsLetter(text[wordStartIdx]))
                    {
                        wordStartIdx--;
                    }
                    wordStartIdx++;

                    var word = text.Substring(wordStartIdx, terminatorIdx - wordStartIdx);
                    if (!Abbreviations.Contains(word))
                    {
                        isSentenceEnd = true;
                    }
                }
            }

            if (isSentenceEnd)
            {
                var sentence = text.Substring(0, terminatorIdx + 1).Trim();
                if (!string.IsNullOrWhiteSpace(sentence))
                {
                    sentences.Add(sentence);
                }
                text = text.Substring(terminatorIdx + 1);
                _buffer.Clear();
                _buffer.Append(text);
                lastSearchIndex = 0;
            }
            else
            {
                lastSearchIndex = terminatorIdx + 1;
            }
        }

        return sentences;
    }

    public string Flush()
    {
        var remaining = _buffer.ToString().Trim();
        _buffer.Clear();
        return remaining;
    }
}