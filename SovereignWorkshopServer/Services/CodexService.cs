using Microsoft.EntityFrameworkCore;
using Microsoft.SemanticKernel.Memory;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using System.Text;

# pragma warning disable SKEXP0001

namespace SovereignWorkshopServer.Services;

public class CodexService : ICodexService
{
    private readonly ApplicationDbContext _db;
    private readonly ISemanticTextMemory _memory;
    private readonly IMemoryStore _memoryStore;
    private readonly ILogger<CodexService> _logger;
    private const string CollectionPrefix = "codex-";

    public CodexService(ApplicationDbContext db, ISemanticTextMemory memory, IMemoryStore memoryStore, ILogger<CodexService> logger)
    {
        _db = db;
        _memory = memory;
        _memoryStore = memoryStore;
        _logger = logger;
    }

    public async Task<CodexEntity> SaveAndEmbedCodexAsync(Guid sessionId, string fileName, string content, CancellationToken ct = default)
    {
        var collectionName = $"{CollectionPrefix}{sessionId}";
        var existingCodex = await _db.Codexes.FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);

        if (existingCodex != null)
        {
            existingCodex.FileName = fileName;
            existingCodex.OriginalContent = content;
            existingCodex.UpdatedUtc = DateTime.UtcNow;
            _db.Codexes.Update(existingCodex);
            _logger.LogInformation("Updated existing codex for session {SessionId}", sessionId);

            // Clear old memories for this collection by deleting and recreating it.
            bool collectionExists = false;
            await foreach (var collection in _memoryStore.GetCollectionsAsync(ct))
            {
                if (collection.Equals(collectionName, StringComparison.OrdinalIgnoreCase))
                {
                    collectionExists = true;
                    break;
                }
            }

            if (collectionExists)
            {
                await _memoryStore.DeleteCollectionAsync(collectionName, ct);
            }
        }
        else
        {
            existingCodex = new CodexEntity
            {
                Id = Guid.NewGuid(),
                SessionId = sessionId,
                FileName = fileName,
                OriginalContent = content,
                ImportedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            _db.Codexes.Add(existingCodex);
            _logger.LogInformation("Created new codex for session {SessionId}", sessionId);
        }

        await _db.SaveChangesAsync(ct);

        // Chunk and embed the new content
        var chunks = ChunkContent(content);
        for (int i = 0; i < chunks.Count; i++)
        {
            await _memory.SaveInformationAsync(collectionName, chunks[i], $"chunk-{i}", cancellationToken: ct);
        }
        _logger.LogInformation("Saved {ChunkCount} chunks to memory for codex in session {SessionId}", chunks.Count, sessionId);

        return existingCodex;
    }

    public async Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default)
    {
        return await _db.Codexes.AsNoTracking().FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);
    }

    public async Task<string> GetContextForMessageAsync(Guid sessionId, string message, CancellationToken ct = default)
    {
        var collectionName = $"{CollectionPrefix}{sessionId}";
        bool collectionExists = false;
        await foreach (var collection in _memoryStore.GetCollectionsAsync(ct))
        {
            if (collection.Equals(collectionName, StringComparison.OrdinalIgnoreCase))
            {
                collectionExists = true;
                break;
            }
        }

        if (!collectionExists)
        {
            return string.Empty; // No codex for this session
        }

        var searchResults = _memory.SearchAsync(collectionName, message, limit: 3, minRelevanceScore: 0.75, cancellationToken: ct);
        var contextBuilder = new StringBuilder();

        await foreach (var result in searchResults)
        {
            contextBuilder.AppendLine(result.Metadata.Text);
        }

        return contextBuilder.ToString();
    }

    private List<string> ChunkContent(string content)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(content)) return chunks;

        var fullContextBuilder = new StringBuilder();

        // 1. Extract and append the overall document title (e.g., "### The Genesis Document: A Summary...")
        var globalTitleMatch = Regex.Match(content, @"^###\s+The\s+Genesis\s+Document:\s+A\s+Summary\s+of\s+the\s+Founding\s+Texts.*$", RegexOptions.Multiline);
        if (globalTitleMatch.Success)
        {
            fullContextBuilder.AppendLine(globalTitleMatch.Value);
            content = content.Substring(globalTitleMatch.Index + globalTitleMatch.Length).Trim();
        }

        // 2. Extract and append the specific book title (e.g., "### The Genesis Document: The Book of...")
        var bookTitleMatch = Regex.Match(content, @"^###\s+The\s+Genesis\s+Document:\s+The\s+Book\s+of\s+.*$", RegexOptions.Multiline);
        if (bookTitleMatch.Success)
        {
            fullContextBuilder.AppendLine(bookTitleMatch.Value);
            content = content.Substring(bookTitleMatch.Index + bookTitleMatch.Length).Trim();
        }

        // 3. Extract and append the book's preamble
        var preambleMatch = Regex.Match(content, @"^\*\*Preamble:\*\*\s*([\s\S]*?)(?=\n\d+\.\s|\n###\s+|$)");
        if (preambleMatch.Success)
        {
            // Check if there's actual content after the **Preamble:** marker and before the next section/end
            var preambleContent = preambleMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(preambleContent))
            {
                fullContextBuilder.AppendLine($"\n**Preamble:** {preambleContent}");
            }
            content = content.Substring(preambleMatch.Index + preambleMatch.Length).Trim();
        } else {
            // If no explicit preamble marker, take a reasonable chunk as implied preamble until first numbered item
            var firstNumberedSectionIndex = Regex.Match(content, @"^\d+\.\s", RegexOptions.Multiline).Index;
            if (firstNumberedSectionIndex > 0) {
                var impliedPreamble = content.Substring(0, firstNumberedSectionIndex).Trim();
                if (!string.IsNullOrWhiteSpace(impliedPreamble)) {
                    fullContextBuilder.AppendLine($"\n{impliedPreamble}");
                }
                content = content.Substring(firstNumberedSectionIndex).Trim();
            }
        }

        var currentSectionPrefix = fullContextBuilder.ToString().Trim();
        if (!string.IsNullOrEmpty(currentSectionPrefix)) {
            currentSectionPrefix += "\n\n"; // Add spacing before section content
        }

        // Now split the remaining content by numbered sections
        var sectionParts = Regex.Split(content, @"(?=\n\d+\.\s)");

        foreach (var part in sectionParts)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;

            // Each 'part' here should be a numbered section. If not, it's an unhandled top-level text after preamble.
            // We will add it as a new chunk and prepend context.
            chunks.Add(currentSectionPrefix + part.Trim());
        }

        // If no sections were found but there's still content, add it as a single chunk with context.
        if (!chunks.Any() && !string.IsNullOrWhiteSpace(content)) {
            chunks.Add(currentSectionPrefix + content.Trim());
        }
        
        // Ensure we don't have empty chunks and return
        return chunks.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
    }
}