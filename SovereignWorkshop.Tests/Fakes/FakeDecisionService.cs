using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Tests.Fakes;
// Fake decision service to capture calls

public class FakeDecisionService : ILibrarianDecisionService
{
    public ConcurrentBag<Guid> CalledIds { get; } = new();

    public Task<DecisionResult> EvaluateAsync(Guid revelationItemId, string contextText, Guid? archivalDecisionId = null,
        CancellationToken cancellationToken = default)
    {
        CalledIds.Add(revelationItemId);
        return Task.FromResult(new DecisionResult { Action = DecisionAction.Accept, Reasoning = "fake", RawModelResponse = "{}" });
    }
}