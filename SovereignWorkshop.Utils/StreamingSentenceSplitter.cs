using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SovereignWorkshop.Server.Services.AudioProcessing;

public sealed class StreamingSentenceSplitter
{
    private readonly StringBuilder _buffer = new();
    
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "vs", "eg", "ie", "etc", "st"
    };

    // Added ',' to act as a clause-level boundary for natural pauses and faster initial TTS chunks
    private static readonly char[] Terminators = { '.', '!', '?', ',', '\n' };

    // Matches emoticons, ornamental dingbats, private use areas, other symbols, and surrogate skin tone ranges
    private static readonly Regex EmojiRegex = new(
        @"[\u2700-\u27BF]|[\uE000-\uF8FF]|\uD83C[\uDC00-\uDFFF]|\uD83D[\uDC00-\uDFFF]|[\u2011-\u26FF]|\uD83E[\uDD10-\uDDFF]|\p{So}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Prevents double spaces from accumulating when emojis are stripped out of a sentence
    private static readonly Regex MultipleSpacesRegex = new(
        @" {2,}", 
        RegexOptions.Compiled);

    public List<string> ProcessToken(string token)
    {
        if (string.IsNullOrEmpty(token))
            return new List<string>();

        // Strip emoji characters from the incoming token before adding to the buffer
        token = EmojiRegex.Replace(token, "");

        _buffer.Append(token);
        var text = _buffer.ToString();

        // Safe cleanup for duplicate spaces
        text = MultipleSpacesRegex.Replace(text, " ");

        _buffer.Clear();
        _buffer.Append(text);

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