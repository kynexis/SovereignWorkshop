using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Librarian.Controllers
{
    [ApiController]
    [Route("api/v1/debug")]
    public class DiagnosticsController : ControllerBase
    {
        private readonly IEmbeddingProvider _emb;
        private readonly IChromaClient _chroma;
        private readonly ILogger<DiagnosticsController> _logger;

        public DiagnosticsController(IEmbeddingProvider emb, IChromaClient chroma, ILogger<DiagnosticsController> logger)
        {
            _emb = emb;
            _chroma = chroma;
            _logger = logger;
        }
        
        [HttpGet("intake-history")]
        public IActionResult GetIntakeHistory()
        {
            var svc = HttpContext.RequestServices.GetService(typeof(ILibrarianService)) as ILibrarianService;
            if (svc == null)
            {
                return StatusCode(500, new { error = "Diagnostics not available: ILibrarianService not resolvable." });
            }

            var list = svc.GetRecentIntakeDecisions();
            return Ok(new { recentIntakeDecisions = list });
        }
        
        // NEW: expose a simple diagnostic endpoint that returns the number of LibrarianDecisionService aborts
        // due to missing Chroma collection/chunk context.
        [HttpGet("decision-failures")]
        public IActionResult GetDecisionFailureCount()
        {
            // Read the static counter from the service class
            long count = SovereignWorkshop.Librarian.Services.LibrarianDecisionService.GetMissingCollectionAbortCount();
            return Ok(new { missingCollectionAbortCount = count });
        }

        // POST /api/v1/debug/compare
        // Body: { "a": "text A", "b": "text B" }
        // Returns: { cosine: 0.999..., dim: 1024, aPreview: "...", bPreview: "..." }
        [HttpPost("compare")]
        public async Task<IActionResult> Compare([FromBody] CompareRequest req, CancellationToken ct)
        {
            if (req == null) return BadRequest("Request body required.");
            var texts = new[] { req.A ?? string.Empty, req.B ?? string.Empty };

            var embeds = await _emb.GenerateEmbeddingsAsync(texts, EmbeddingType.Query, ct).ConfigureAwait(false);
            if (embeds == null || embeds.Count < 2) return StatusCode(500, new { error = "No embeddings returned." });

            var a = embeds[0].ToArray();
            var b = embeds[1].ToArray();

            if (a.Length != b.Length) return StatusCode(500, new { error = "Embedding dimension mismatch." });

            // compute cosine similarity
            double dot = 0, na = 0, nb = 0;
            for (int i = 0; i < a.Length; i++)
            {
                dot += (double)a[i] * b[i];
                na += (double)a[i] * a[i];
                nb += (double)b[i] * b[i];
            }
            var denom = Math.Sqrt(na) * Math.Sqrt(nb);
            var cosine = denom > 0 ? dot / denom : 0.0;

            return Ok(new
            {
                cosine,
                dim = a.Length,
                aPreview = string.Join(",", a.Take(8).Select(f => f.ToString("F6"))),
                bPreview = string.Join(",", b.Take(8).Select(f => f.ToString("F6"))),
            });
        }

        // GET /api/v1/debug/chroma-metadata/{collectionName}/{id}
        // Returns the top-1 metadata and distances for the given id (by querying Chroma with the id's vector if possible).
        [HttpGet("chroma-metadata/{collectionName}/{id}")]
        public async Task<IActionResult> GetChromaMetadata(string collectionName, string id, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(collectionName) || string.IsNullOrWhiteSpace(id)) return BadRequest("collectionName and id required.");

            try
            {
                // Resolve collection id (ensure we query the same collection used for upserts)
                var collection = await _chroma.GetOrCreateCollectionAsync(collectionName, ct).ConfigureAwait(false);
                if (collection == null || string.IsNullOrWhiteSpace(collection.Id))
                    return StatusCode(500, new { error = "Could not resolve Chroma collection id for " + collectionName });

                // Now call GetRecordsAsync with the collection.Id (UUID)
                var records = await _chroma.GetRecordsAsync(collection.Id, new[] { id }, null, 1, ct).ConfigureAwait(false);

                // records.Documents / records.Metadatas follow the same shape as Query results: lists of lists
                // We'll take the first entry if present.
                object? doc = null;
                Dictionary<string, object>? metadata = null;
                if (records != null)
                {
                    if (records.Documents != null && records.Documents.Count > 0 && records.Documents[0].Count > 0)
                    {
                        doc = records.Documents[0][0];
                    }

                    if (records.Metadatas != null && records.Metadatas.Count > 0 && records.Metadatas[0].Count > 0)
                    {
                        metadata = records.Metadatas[0][0];
                    }
                }

                var resp = new { document = doc, metadata };
                return Ok(resp);
            }
            catch (NotImplementedException)
            {
                return StatusCode(501, new { error = "ChromaClient does not support direct document fetch in this build." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DiagnosticsController: GetChromaMetadata failed for {Collection}/{Id}", collectionName, id);
                return StatusCode(500, new { error = ex.Message });
            }
        }
    }

    public class CompareRequest
    {
        public string? A { get; set; }
        public string? B { get; set; }
    }
}