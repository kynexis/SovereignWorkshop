using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Librarian.Models;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Librarian.Tests
{
    // Fake decision service to capture calls
    class FakeDecisionService : ILibrarianDecisionService
    {
        public ConcurrentBag<Guid> CalledIds { get; } = new();

        public Task<DecisionResult> EvaluateAsync(Guid revelationItemId, string contextText, CancellationToken cancellationToken = default)
        {
            CalledIds.Add(revelationItemId);
            return Task.FromResult(new DecisionResult { Action = DecisionAction.Accept, Reasoning = "fake", RawModelResponse = "{}" });
        }
    }

    public class DecisionBackgroundWorkerTests
    {
        [Fact(Timeout = 5000)]
        public async Task WorkerProcessesQueuedRequests()
        {
            var queue = new DecisionQueue(capacity: 10);
            var fake = new FakeDecisionService();

            // Build a minimal IServiceProvider that will return the fake ILibrarianDecisionService from scopes.
            var services = new ServiceCollection();
            services.AddSingleton<ILibrarianDecisionService>(sp => fake);
            var provider = services.BuildServiceProvider();

            var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
            var logger = new NullLogger<DecisionBackgroundWorker>();

            // create worker with IServiceProvider (the worker will CreateScope() and resolve ILibrarianDecisionService)
            var worker = new DecisionBackgroundWorker(queue, provider, logger, config);

            using var cts = new CancellationTokenSource();
            // run worker in background
            var runTask = worker.StartAsync(cts.Token);

            // enqueue a request
            var id = Guid.NewGuid();
            await queue.Writer.WriteAsync(new DecisionRequest(id, "ctx", "col"));

            // wait a little for the worker to process
            await Task.Delay(800);

            // stop the worker
            await worker.StopAsync(CancellationToken.None);

            Assert.Contains(id, fake.CalledIds);
        }
    }
}