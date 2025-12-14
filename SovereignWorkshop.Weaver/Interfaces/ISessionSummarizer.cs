using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Weaver.Interfaces;

public interface ISessionSummarizer
{
    Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default);
    Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage> batch, string? conversationId, CancellationToken cancellationToken = default);
}
