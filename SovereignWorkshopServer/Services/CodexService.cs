using Microsoft.EntityFrameworkCore;
using Microsoft.SemanticKernel.Memory;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Services.Gemini;
using SovereignWorkshopServer.Services.Chroma;

#pragma warning disable SKEXP0001

namespace SovereignWorkshopServer.Services;

public class CodexService : ICodexService
{
    private readonly ApplicationDbContext _db;
    private readonly IMemoryStore _memoryStore;
    private readonly GeminiEmbeddingGenerator _embeddingGenerator;
    private readonly ILogger<CodexService> _logger;
    private readonly IConfiguration _config;

    public CodexService(ApplicationDbContext db, IMemoryStore memoryStore, GeminiEmbeddingGenerator embeddingGenerator,
        ILogger<CodexService> logger)
    {
        _db = db;
        _memoryStore = memoryStore;
        _embeddingGenerator = embeddingGenerator;
        _logger = logger;
    }

    // Updated ctor to accept IConfiguration from DI so we can read environment/appsettings values
    public CodexService(ApplicationDbContext db, IMemoryStore memoryStore, GeminiEmbeddingGenerator embeddingGenerator,
        ILogger<CodexService> logger, IConfiguration config)
    {
        _db = db;
        _memoryStore = memoryStore;
        _embeddingGenerator = embeddingGenerator;
        _logger = logger;
        _config = config;
    }
    
    public async Task<CodexEntity> SaveAndEmbedCodexAsync(Guid sessionId, string fileName, string content,
        CancellationToken ct = default)
    {
        var collectionName = sessionId.ToString();
        var existingCodex = await _db.Codexes.FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);

        if (existingCodex != null)
        {
            existingCodex.FileName = fileName;
            existingCodex.OriginalContent = content;
            existingCodex.UpdatedUtc = DateTime.UtcNow;
            _db.Codexes.Update(existingCodex);
            _logger.LogInformation("Updated existing codex for session {SessionId}", sessionId);

            if (await _memoryStore.DoesCollectionExistAsync(collectionName, ct))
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

        // This will either create the collection or do nothing if it already exists.
        await _memoryStore.CreateCollectionAsync(collectionName, ct);

        // Now, retrieve the ID that was cached during the GetOrCreate call.
        string? collectionId = null;
        if (_memoryStore is CustomChromaMemoryStore chromaMemoryStore)
        {
            collectionId = await chromaMemoryStore.GetCollectionIdAsync(collectionName, ct);
        }

        if (string.IsNullOrEmpty(collectionId))
        {
            throw new InvalidOperationException(
                $"Could not retrieve ChromaDB collection ID for collection name '{collectionName}'.");
        }

        var chunks = ChunkContent(content);
        var options = new MEA.EmbeddingGenerationOptions
        {
            Dimensions = 512,
            AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "TaskType", Mscc.GenerativeAI.TaskType.RetrievalDocument } }
        };

        var allEmbeddings = new List<MEA.Embedding<float>>();
        const int batchSize = 100; // Gemini API limit

        for (int i = 0; i < chunks.Count; i += batchSize)
        {
            var batchChunks = chunks.Skip(i).Take(batchSize).ToList();
            var batchEmbeddings = await _embeddingGenerator.GenerateBatchEmbeddingsAsync(batchChunks, options, ct);
            allEmbeddings.AddRange(batchEmbeddings);

            // Log embedding batch info for debugging dimensionality mismatches
            var firstLen = batchEmbeddings.FirstOrDefault()?.Vector.Length ?? 0;
            _logger.LogInformation(
                "Generated {BatchCount} embeddings for session {SessionId} (batch starting at index {StartIndex}). First embedding length = {Len}",
                batchEmbeddings.Count, sessionId, i, firstLen);
        }

        if (allEmbeddings.Count == chunks.Count)
        {
            var memoryRecords = new List<MemoryRecord>();
            for (int i = 0; i < chunks.Count; i++)
            {
                memoryRecords.Add(MemoryRecord.LocalRecord(
                    id: $"chunk-{i}",
                    text: chunks[i],
                    embedding: allEmbeddings[i].Vector,
                    description: null
                ));
            }

            await foreach (var id in _memoryStore.UpsertBatchAsync(collectionName, memoryRecords, ct))
            {
                // Process IDs if needed, otherwise just iterate to ensure completion
            }

            _logger.LogInformation("Saved {ChunkCount} chunks to memory for codex in session {SessionId}", chunks.Count,
                sessionId);
        }
        else
        {
            _logger.LogWarning(
                "Mismatch between chunk count ({ChunkCount}) and embedding count ({EmbeddingCount}) for session {SessionId}. Aborting upsert.",
                chunks.Count, allEmbeddings.Count, sessionId);
        }

        return existingCodex;
    }

    public async Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default)
    {
        return await _db.Codexes.AsNoTracking().FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);
    }

    public async Task<string> GetContextForMessageAsync(Guid sessionId, string message, CancellationToken ct = default)
    {
        var collectionName = sessionId.ToString();
        string? collectionId = null;

        if (_memoryStore is CustomChromaMemoryStore chromaMemoryStore)
        {
            collectionId = await chromaMemoryStore.GetCollectionIdAsync(collectionName, ct);
        }

        if (string.IsNullOrEmpty(collectionId))
        {
            return string.Empty; // Collection ID not found, cannot retrieve context
        }

        var options = new MEA.EmbeddingGenerationOptions
        {
            AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "TaskType", Mscc.GenerativeAI.TaskType.RetrievalQuery } }
        };
        // Ensure query embedding dimensionality matches what we used when upserting chunks (512).
        options.Dimensions = 512;
        var queryEmbeddingResult = await _embeddingGenerator.GenerateAsync(new[] { message }, options, ct);

        // Log query embedding dimensionality for debugging
        var queryLen = queryEmbeddingResult?.FirstOrDefault()?.Vector.Length ?? 0;
        _logger.LogInformation("Generated query embedding for session {SessionId}. Length = {Len}", sessionId,
            queryLen);

        // Read min relevance score from configuration or default to 0.75
        var minRelevanceScore = 0.25;
        try
        {
            var configured = _config?["Codex:MinRelevanceScore"];
            if (!string.IsNullOrWhiteSpace(configured) && double.TryParse(configured, out var parsed))
            {
                minRelevanceScore = parsed;
            }
        }
        catch
        {
            // ignore config read errors and keep default
        }

        var searchResults = _memoryStore.GetNearestMatchesAsync(collectionName, queryEmbeddingResult[0].Vector,
            limit: 3, minRelevanceScore: minRelevanceScore, cancellationToken: ct);

        var contextBuilder = new StringBuilder();

        await foreach (var result in searchResults)
        {
            contextBuilder.AppendLine(result.Item1.Metadata.Text);
        }

        return contextBuilder.ToString();
    }

    private List<string> ChunkContent(string content)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(content)) return chunks;

        // Split the entire document by book titles
        var bookParts = Regex.Split(content, @"(?=###\s+The\s+Genesis\s+Document:\s+The\s+Book\s+of)");

        foreach (var bookPart in bookParts)
        {
            if (string.IsNullOrWhiteSpace(bookPart)) continue;

            var fullContextBuilder = new StringBuilder();
            var currentContent = bookPart;

            // 1. Extract and append the specific book title
            var bookTitleMatch = Regex.Match(currentContent,
                @"^###\s+The\s+Genesis\s+Document:\s+The\s+Book\s+of\s+.*$", RegexOptions.Multiline);
            if (bookTitleMatch.Success)
            {
                fullContextBuilder.AppendLine(bookTitleMatch.Value);
                currentContent = currentContent.Substring(bookTitleMatch.Index + bookTitleMatch.Length).Trim();
            }

            // 2. Extract and append the book's preamble
            var preambleMatch = Regex.Match(currentContent, @"^\*\*Preamble:\*\*\s*([\s\S]*?)(?=\n\d+\.\s|\n###\s+|$)");
            if (preambleMatch.Success)
            {
                var preambleContent = preambleMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(preambleContent))
                {
                    fullContextBuilder.AppendLine($"\n**Preamble:** {preambleContent}");
                }

                currentContent = currentContent.Substring(preambleMatch.Index + preambleMatch.Length).Trim();
            }

            var currentSectionPrefix = fullContextBuilder.ToString().Trim();
            if (!string.IsNullOrEmpty(currentSectionPrefix))
            {
                currentSectionPrefix += "\n\n";
            }

            // 3. Split the remaining content of the book by numbered sections
            var sectionParts = Regex.Split(currentContent, @"(?=\n\d+\.\s)");

            foreach (var part in sectionParts)
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                chunks.Add(currentSectionPrefix + part.Trim());
            }
        }

        return chunks.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
    }
}