using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Core.Services;

public class QuestionService : IQuestionService
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingQuestions = new();
    private readonly ConcurrentDictionary<string, string> _pendingQuestionText = new();
    private readonly ILogger<QuestionService> _logger;
    private readonly TimeSpan _questionTimeout;

    public QuestionService(ILogger<QuestionService>? logger = null, TimeSpan? questionTimeout = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _questionTimeout = questionTimeout ?? TimeSpan.FromMinutes(10);
    }

    public async Task<string> AskQuestionAsync(string sessionId, string question, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingQuestions[sessionId] = tcs;
        _pendingQuestionText[sessionId] = question;

        _logger.LogInformation("QuestionService: awaiting question answer for session {SessionId}. Question: {Question}", sessionId, question);

        try
        {
            using var reg = ct.Register(() => tcs.TrySetException(new OperationCanceledException()));

            var answerTask = tcs.Task;
            var timeoutTask = Task.Delay(_questionTimeout, ct);

            var completedTask = await Task.WhenAny(answerTask, timeoutTask).ConfigureAwait(false);

            if (completedTask == timeoutTask)
            {
                _logger.LogWarning("QuestionService: question timeout for session {SessionId} after {Timeout}s. Returning default answer.", sessionId, _questionTimeout.TotalSeconds);
                return "No response received within timeout. Proceed with your best judgment based on the available context.";
            }

            return await answerTask.ConfigureAwait(false);
        }
        finally
        {
            _pendingQuestions.TryRemove(sessionId, out _);
            _pendingQuestionText.TryRemove(sessionId, out _);
        }
    }

    public Task CompleteQuestionAsync(string sessionId, string answer)
    {
        if (_pendingQuestions.TryRemove(sessionId, out var tcs))
        {
            tcs.TrySetResult(answer);
            _logger.LogInformation("QuestionService: question answered for session {SessionId}. Answer: {Answer}", sessionId, answer);
            return Task.CompletedTask;
        }

        _logger.LogWarning("QuestionService: no pending question for session {SessionId}", sessionId);
        return Task.CompletedTask;
    }

    public bool HasPendingQuestion(string key)
    {
        return _pendingQuestions.ContainsKey(key);
    }

    public string? GetPendingQuestion(string sessionId)
    {
        return _pendingQuestionText.TryGetValue(sessionId, out var question) ? question : null;
    }

    public Task ClearQuestionAsync(string sessionId)
    {
        if (_pendingQuestions.TryRemove(sessionId, out var tcs))
        {
            tcs.TrySetResult("No response provided. Question dismissed by user.");
            _logger.LogInformation("QuestionService: question cleared for session {SessionId}", sessionId);
        }
        _pendingQuestionText.TryRemove(sessionId, out _);
        return Task.CompletedTask;
    }
}
