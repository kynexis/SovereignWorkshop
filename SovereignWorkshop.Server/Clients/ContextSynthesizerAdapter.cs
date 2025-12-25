// C#

using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Clients;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Server.Clients
{
    /// <summary>
    /// Lightweight IContextSynthesizer that delegates synthesis to the remote Weaver API.
    /// Keeps dependency surface small (IWeaverApiClient + ILogger) so the Server host doesn't need the full Weaver service graph.
    /// </summary>
    public class ContextSynthesizerAdapter : IContextSynthesizer
    {
        private readonly IWeaverApiClient _weaverApiClient;
        private readonly ILogger<ContextSynthesizerAdapter> _logger;

        public ContextSynthesizerAdapter(IWeaverApiClient weaverApiClient, ILogger<ContextSynthesizerAdapter> logger)
        {
            _weaverApiClient = weaverApiClient ?? throw new ArgumentNullException(nameof(weaverApiClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<string> ProcessAndInjectContextAsync(
            List<string> rawContextChunks,
            IEnumerable<string> attachmentDescriptions,
            string userQuery,
            IReadOnlyList<ServerMessage> currentConversation,
            Guid sessionId,
            List<string> linkedCollectionNames,
            ModelSettings? modelSettings = null,
            CancellationToken ct = default)
        {
            try
            {
                // Build a SynthRequest that mirrors what WeaverController expects.
                var req = new SynthRequest
                {
                    RetrievedChunks = rawContextChunks != null && rawContextChunks.Any() ? rawContextChunks : null,
                    AttachmentDescriptions = attachmentDescriptions != null && attachmentDescriptions.Any()
                        ? attachmentDescriptions.ToList()
                        : null,
                    UserQuery = userQuery ?? string.Empty,
                    SessionId = sessionId == Guid.Empty ? null : sessionId.ToString(),
                    CollectionNames = linkedCollectionNames != null && linkedCollectionNames.Any()
                        ? linkedCollectionNames
                        : null,
                    ModelSettings = modelSettings
                };

                // Call remote Weaver synth endpoint (System B) synchronously (we await result here because caller expects a string).
                var resp = await _weaverApiClient.SynthesizeContextAsync(req, ct).ConfigureAwait(false);
                if (resp == null)
                {
                    _logger.LogWarning(
                        "ContextSynthesizerAdapter: Weaver returned null SynthResponse for session {SessionId}",
                        sessionId);
                    return string.Empty;
                }

                _logger.LogDebug(
                    "ContextSynthesizerAdapter: received synthesized context (len={Len}, truncated={Trunc}) for session {SessionId}",
                    resp.SynthesizedContext?.Length ?? 0, resp.Truncated, sessionId);

                return resp.SynthesizedContext ?? string.Empty;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("ContextSynthesizerAdapter: synthesis cancelled for session {SessionId}",
                    sessionId);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "ContextSynthesizerAdapter: failed to synthesize context for session {SessionId}. Falling back to empty string.",
                    sessionId);
                return string.Empty;
            }
        }
    }
}