using Microsoft.EntityFrameworkCore;
using Microsoft.SemanticKernel.Memory;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Services.Chroma_Obsolete;
using MEA = Microsoft.Extensions.AI;

#pragma warning disable SKEXP0001

namespace SovereignWorkshopServer.Services;

public class CodexService : ICodexService
{
    private readonly ApplicationDbContext _db;
    private readonly IMemoryStore _memoryStore;
    private readonly MEA.IEmbeddingGenerator<string, MEA.Embedding<float>> _embeddingGenerator;
    private readonly ILogger<CodexService> _logger;
    private readonly IConfiguration _config;

    public CodexService(ApplicationDbContext db, IMemoryStore memoryStore, MEA.IEmbeddingGenerator<string, MEA.Embedding<float>> embeddingGenerator,
        ILogger<CodexService> logger, IConfiguration config)
    {
        _db = db;
        _memoryStore = memoryStore;
        _embeddingGenerator = embeddingGenerator;
        _logger = logger;
        _config = config;
    }

    public async Task<CodexEntity> SaveAndEmbedCodexAsync(Guid sessionId, string collectionName, string fileName,
        string content,
        int dimension = 1024, CancellationToken ct = default)
    {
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
            Dimensions = dimension,
            AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "EmbeddingType", EmbeddingType.Document } }
        };


        var allEmbeddings = new List<MEA.Embedding<float>>();
        const int batchSize = 100; // Batch size for embedding generation

        for (int i = 0; i < chunks.Count; i += batchSize)
        {
            var batchChunks = chunks.Skip(i).Take(batchSize).ToList();
            // Use the provider-agnostic MEA.GenerateAsync. Provider-specific batching is handled inside the concrete generator.
            var batchResult = await _embeddingGenerator.GenerateAsync(batchChunks, options, ct).ConfigureAwait(false);
            // Robustly collect embeddings by iterating the result (works whether GeneratedEmbeddings exposes a property or implements IEnumerable).
            var batchEmbeddings = new List<MEA.Embedding<float>>();
            if (batchResult != null)
            {
                foreach (var emb in batchResult)
                {
                    if (emb != null) batchEmbeddings.Add(emb);
                }
            }

            allEmbeddings.AddRange(batchEmbeddings);
 
            // Log embedding batch info for debugging dimensionality mismatches
            var firstLen = batchEmbeddings.FirstOrDefault()?.Vector.Length ?? 0;
            _logger.LogInformation(
                "Generated {BatchCount} embeddings for collection {CollectionName} (batch starting at index {StartIndex}). First embedding length = {Len}",
                batchEmbeddings.Count, collectionName, i, firstLen);
        }

        if (allEmbeddings.Count == chunks.Count)
        {
            var memoryRecords = new List<MemoryRecord>();
            for (int i = 0; i < chunks.Count; i++)
            {
                memoryRecords.Add(MemoryRecord.LocalRecord(
                    id: $"chunk-{i}",
                    text: chunks[i],
                    // Convert ReadOnlyMemory<float> to float[] for the memory store
                    embedding: allEmbeddings[i].Vector.ToArray(),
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

    public async Task EmbedDocumentAsync(string collectionName, string fileName, string content, int dimension = 1024,
        CancellationToken ct = default)
    {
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
            Dimensions = dimension,
            AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "EmbeddingType", EmbeddingType.Document } }
        };


        var allEmbeddings = new List<MEA.Embedding<float>>();
        const int batchSize = 100; // Batch size for embedding generation

        for (int i = 0; i < chunks.Count; i += batchSize)
        {
            var batchChunks = chunks.Skip(i).Take(batchSize).ToList();
            // Use the provider-agnostic MEA.GenerateAsync. Provider-specific batching is handled inside the concrete generator.
            var batchResult = await _embeddingGenerator.GenerateAsync(batchChunks, options, ct).ConfigureAwait(false);
            // Robustly collect embeddings by iterating the result (works whether GeneratedEmbeddings exposes a property or implements IEnumerable).
            var batchEmbeddings = new List<MEA.Embedding<float>>();
            if (batchResult != null)
            {
                foreach (var emb in batchResult)
                {
                    if (emb != null) batchEmbeddings.Add(emb);
                }
            }

            allEmbeddings.AddRange(batchEmbeddings);
 
            // Log embedding batch info for debugging dimensionality mismatches
            var firstLen = batchEmbeddings.FirstOrDefault()?.Vector.Length ?? 0;
            _logger.LogInformation(
                "Generated {BatchCount} embeddings for collection {CollectionName} (batch starting at index {StartIndex}). First embedding length = {Len}",
                batchEmbeddings.Count, collectionName, i, firstLen);
        }

        if (allEmbeddings.Count == chunks.Count)
        {
            var memoryRecords = new List<MemoryRecord>();
            for (int i = 0; i < chunks.Count; i++)
            {
                memoryRecords.Add(MemoryRecord.LocalRecord(
                    id: $"chunk-{i}",
                    text: chunks[i],
                    // Convert ReadOnlyMemory<float> to float[] for the memory store
                    embedding: allEmbeddings[i].Vector.ToArray(),
                    description: null
                ));
            }

            await foreach (var id in _memoryStore.UpsertBatchAsync(collectionName, memoryRecords, ct))
            {
                // Process IDs if needed, otherwise just iterate to ensure completion
            }

            _logger.LogInformation("Saved {ChunkCount} chunks to memory for collection {CollectionName}", chunks.Count,
                collectionName);
        }
        else
        {
            _logger.LogWarning(
                "Mismatch between chunk count ({ChunkCount}) and embedding count ({EmbeddingCount}) for collection {CollectionName}. Aborting upsert.",
                chunks.Count, allEmbeddings.Count, collectionName);
        }
    }

    public async Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default)
    {
        return await _db.Codexes.AsNoTracking().FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);
    }

    public async Task<List<string>> GetContextForMessageAsync(string collectionName, string message,
        double? minRelevanceScore, CancellationToken ct = default)
    {
        string? collectionId = null;

        if (_memoryStore is CustomChromaMemoryStore chromaMemoryStore)
        {
            collectionId = await chromaMemoryStore.GetCollectionIdAsync(collectionName, ct);
        }

        if (string.IsNullOrEmpty(collectionId))
        {
            return new List<string>(); // Collection ID not found, cannot retrieve context
        }

        var options = new MEA.EmbeddingGenerationOptions
        {
            AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "EmbeddingType", EmbeddingType.Query } }
        };
        // Ensure query embedding dimensionality matches what we used when upserting chunks (read from config or default).
        try
        {
            var configured = _config?["Codex:EmbeddingDimension"];
            if (!string.IsNullOrWhiteSpace(configured) && int.TryParse(configured, out var parsedDim))
            {
                options.Dimensions = parsedDim;
            }
            else
            {
                options.Dimensions = 1024;
            }
        }
        catch
        {
            options.Dimensions = 1024;
        }
        var queryEmbeddingResult = await _embeddingGenerator.GenerateAsync(new[] { message }, options, ct);

        // Log query embedding dimensionality for debugging
        var queryLen = queryEmbeddingResult?.FirstOrDefault()?.Vector.Length ?? 0;
        _logger.LogInformation("Generated query embedding for collection {CollectionName}. Length = {Len}",
            collectionName,
            queryLen);

        // Read min relevance score from configuration or default to 0.75
        var relevanceScore = 0.75;
        if (minRelevanceScore.HasValue)
        {
            relevanceScore = minRelevanceScore.Value;
        }
        else
        {
            try
            {
                var configured = _config?["Codex:MinRelevanceScore"];
                if (!string.IsNullOrWhiteSpace(configured) && double.TryParse(configured, out var parsed))
                {
                    relevanceScore = parsed;
                }
            }
            catch
            {
                // ignore config read errors and keep default
            }
        }

        // Convert query embedding to float[] for the memory store API
        var queryVector = queryEmbeddingResult?.FirstOrDefault()?.Vector.ToArray() ?? Array.Empty<float>();
        var searchResults = _memoryStore.GetNearestMatchesAsync(collectionName, queryVector,
            limit: 3, minRelevanceScore: relevanceScore, cancellationToken: ct);

        var contextChunks = new List<string>();

        await foreach (var result in searchResults)
        {
            if (result.Item1.Metadata.Text is not null)
            {
                contextChunks.Add(result.Item1.Metadata.Text);
            }
        }

        return contextChunks;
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