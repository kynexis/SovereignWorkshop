// C#

using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Weaver.Api.Interfaces;

namespace SovereignWorkshop.Server.Clients
{
    /// <summary>
    /// Lightweight IContextWeaver that delegates to the remote Weaver API (IWeaverApiClient).
    /// Returns quickly and runs the hand-off in background (fire-and-forget) as the IContextWeaver contract expects.
    /// Does not require the Weaver project's ISummarizer/SessionSummarizer/etc.
    /// </summary>
    public class ContextWeaverAdapter : IContextWeaver
    {
        private readonly IWeaverApiClient _weaverApiClient;
        private readonly ILogger<ContextWeaverAdapter> _logger;

        public ContextWeaverAdapter(IWeaverApiClient weaverApiClient, ILogger<ContextWeaverAdapter> logger)
        {
            _weaverApiClient = weaverApiClient ?? throw new ArgumentNullException(nameof(weaverApiClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task TriggerWeaveInBackgroundAsync(
            IReadOnlyList<ServerMessage> currentConversation,
            string? conversationId,
            Func<List<ServerMessage>, string?, int?, Task>? onArchived = null,
            int? targetTokenBudget = null,
            CancellationToken cancellationToken = default)
        {
            // Non-blocking: fire-and-forget background task
            _ = Task.Run(async () =>
            {
                try
                {
                    if (currentConversation == null || currentConversation.Count == 0)
                    {
                        _logger.LogDebug("ContextWeaverAdapter: nothing to archive for conversation {ConversationId}",
                            conversationId);
                        return;
                    }

                    var volume = new ArchiveVolumeDto
                    {
                        Id = Guid.NewGuid(),
                        ConversationId = conversationId ?? string.Empty,
                        CreatedUtc = DateTime.UtcNow,
                        Lines = currentConversation.Select((msg, idx) => new ArchiveLineDto
                        {
                            Id = Guid.NewGuid(),
                            VolumeId = Guid.Empty,
                            Sequence = idx + 1,
                            JsonLine = System.Text.Json.JsonSerializer.Serialize(new
                            {
                                SemanticRole = msg.SemanticRole,
                                CreatedUtc = msg.CreatedUtc,
                                Contents = msg.Contents?.Select(c => new { c.Text, c.MediaType, c.AttachmentId })
                            }),
                            CreatedUtc = DateTime.UtcNow
                        }).ToList()
                    };

                    var resp = await _weaverApiClient.PostVolumeAsync(volume, cancellationToken).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        _logger.LogWarning(
                            "ContextWeaverAdapter: PostVolumeAsync returned {Status} for volume {VolumeId}",
                            resp.StatusCode, volume.Id);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "ContextWeaverAdapter: successfully POSTed archive volume {VolumeId} to Weaver", volume.Id);
                    }

                    // Call the onArchived callback if provided. We don't have a summary/token-count from the remote call here.
                    if (onArchived != null)
                    {
                        try
                        {
                            var archived = currentConversation.ToList();
                            await onArchived(archived, null, null).ConfigureAwait(false);
                        }
                        catch (Exception cbEx)
                        {
                            _logger.LogWarning(cbEx,
                                "ContextWeaverAdapter: onArchived callback threw for conversation {ConversationId}",
                                conversationId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "ContextWeaverAdapter: failed posting volume for conversation {ConversationId}",
                        conversationId);
                }
            }, cancellationToken);

            return Task.CompletedTask;
        }
    }
}