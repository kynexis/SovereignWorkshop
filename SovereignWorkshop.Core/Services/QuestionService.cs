using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Core.Services;

public class QuestionService : IQuestionService
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingQuestions = new();
    private readonly ILogger<QuestionService> _logger;

    public QuestionService(ILogger<QuestionService>? logger = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<string> AskQuestionAsync(string sessionId, string question, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingQuestions[sessionId] = tcs;

        _logger.LogDebug("QuestionService: awaiting question answer for session {SessionId}", sessionId);

        try
        {
            using var reg = ct.Register(() => tcs.TrySetException(new OperationCanceledException()));
            var answer = await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
            return answer;
        }
        finally
        {
            _pendingQuestions.TryRemove(sessionId, out _);
        }
    }

    public Task CompleteQuestionAsync(string sessionId, string answer)
    {
        if (_pendingQuestions.TryRemove(sessionId, out var tcs))
        {
            tcs.TrySetResult(answer);
            _logger.LogDebug("QuestionService: question answered for session {SessionId}", sessionId);
            return Task.CompletedTask;
        }

        _logger.LogWarning("QuestionService: no pending question for session {SessionId}", sessionId);
        return Task.CompletedTask;
    }
}
