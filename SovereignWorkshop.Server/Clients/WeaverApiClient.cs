using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Server.Clients
{
    public class WeaverApiClient : IWeaverApiClient
    {
        private readonly HttpClient _http;
        private readonly ILogger<WeaverApiClient> _logger;

        public WeaverApiClient(HttpClient http, ILogger<WeaverApiClient> logger)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<OperationStatusDto> StartMigrationFromContentAsync(string content, string? collectionNameHint, CancellationToken ct = default)
        {
            var req = new { content, collectionNameHint };
            var resp = await _http.PostAsJsonAsync("api/v1/weaver/migration/content", req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("WeaverApiClient: migration request returned {Status}", resp.StatusCode);
                resp.EnsureSuccessStatusCode();
            }
            var op = await resp.Content.ReadFromJsonAsync<OperationStatusDto>(cancellationToken: ct).ConfigureAwait(false);
            return op ?? throw new InvalidOperationException("Weaver API returned no body");
        }

        public async Task<OperationStatusDto> PostMigrationMultipartAsync(string filePath, string? collectionNameHint, CancellationToken ct = default)
        {
            using var form = new MultipartFormDataContent();
            await using var fs = File.OpenRead(filePath);
            var streamContent = new StreamContent(fs);
            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(streamContent, "file", Path.GetFileName(filePath));
            if (!string.IsNullOrWhiteSpace(collectionNameHint))
                form.Add(new StringContent(collectionNameHint), "collectionNameHint");

            var resp = await _http.PostAsync("api/v1/weaver/migration", form, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var op = await resp.Content.ReadFromJsonAsync<OperationStatusDto>(cancellationToken: ct).ConfigureAwait(false);
            return op ?? throw new InvalidOperationException("Weaver API returned no body");
        }

        // call the Weaver synth endpoint (System B will Retrieve+Synthesize when needed)
        public async Task<SynthResponse> SynthesizeContextAsync(SynthRequest request, CancellationToken ct = default)
        {
            var resp = await _http.PostAsJsonAsync("api/v1/weaver/synthesize", request, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("WeaverApiClient: synth request returned {Status}", resp.StatusCode);
                resp.EnsureSuccessStatusCode();
            }

            var synth = await resp.Content.ReadFromJsonAsync<SynthResponse>(cancellationToken: ct).ConfigureAwait(false);
            return synth ?? new SynthResponse { SynthesizedContext = string.Empty, Truncated = false };
        }

        // POST a persisted ArchiveVolumeDto (JSON) to Weaver for weaving/summarization.
        // Returns a generic result object (could be adjusted to a typed DTO).
        public async Task<HttpResponseMessage> PostVolumeAsync(ArchiveVolumeDto volume, CancellationToken ct = default)
        {
            if (volume == null) throw new ArgumentNullException(nameof(volume));
            var resp = await _http.PostAsJsonAsync("api/v1/weaver/weave/volume", volume, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("WeaverApiClient: PostVolumeAsync returned {Status}", resp.StatusCode);
            }

            return resp;
        }
    }
}