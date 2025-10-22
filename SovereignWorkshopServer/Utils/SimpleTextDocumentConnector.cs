using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.SemanticKernel.Plugins.Document;

namespace SovereignWorkshopServer.Utils.SharedUtils;

// Minimal plain-text document connector for DocumentPlugin (reads/writes UTF-8 text).
// Keeps DocumentPlugin usable for JSONL/plain text archives without pulling in Word/Office connectors.
[Experimental("SKEXP0050")]
internal sealed class SimpleTextDocumentConnector : IDocumentConnector
{
    public void Initialize(Stream stream)
    {
        // Nothing to initialize for plain text
    }

    public string ReadText(Stream? stream)
    {
        if (stream == null) return string.Empty;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        stream.Seek(0, SeekOrigin.Begin);
        return reader.ReadToEnd();
    }

    public void AppendText(Stream? stream, string text)
    {
        if (stream == null) return;
        // Append by writing at end of stream
        if (stream.CanSeek) stream.Seek(0, SeekOrigin.End);
        using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(text);
        writer.Flush();
    }
}
