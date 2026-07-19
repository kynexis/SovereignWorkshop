using System.Collections.Concurrent;

namespace SovereignWorkshop.Core.Interfaces;

public interface IQuestionService
{
    Task<string> AskQuestionAsync(string sessionId, string question, CancellationToken ct = default);
    Task CompleteQuestionAsync(string sessionId, string answer);
    bool HasPendingQuestion(string key);
    string? GetPendingQuestion(string sessionId);
    Task ClearQuestionAsync(string sessionId);
}
