// language: csharp
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Polly;
using Polly.Bulkhead;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace SovereignWorkshop.Server.Policies
{
    /// <summary>
    /// Holds the policy instances and exposes them to consumers.
    /// Centralizes all tuning so Program.cs does not get cluttered.
    /// </summary>
    public sealed class ToolExecutionPolicyProvider
    {
        public IAsyncPolicy<string> ToolExecutionPolicy { get; }
        public AsyncCircuitBreakerPolicy<string> CircuitBreakerPolicy { get; }

        public ToolExecutionPolicyProvider(IAsyncPolicy<string> policy, AsyncCircuitBreakerPolicy<string> circuit)
        {
            ToolExecutionPolicy = policy ?? throw new ArgumentNullException(nameof(policy));
            CircuitBreakerPolicy = circuit ?? throw new ArgumentNullException(nameof(circuit));
        }
    }

    public static class ToolExecutionPolicies
    {
        /// <summary>
        /// Registers the tool execution policies and exposes a ToolExecutionPolicyProvider for diagnostic queries.
        /// </summary>
        public static IServiceCollection AddToolExecutionPolicies(this IServiceCollection services, Action<ToolExecutionPolicyOptions>? configure = null)
        {
            var opts = new ToolExecutionPolicyOptions();
            configure?.Invoke(opts);

            // Timeout (typed)
            var timeoutPolicy = Policy.TimeoutAsync<string>(opts.Timeout, TimeoutStrategy.Optimistic);

            // Retry (transient) - typed
            var retryPolicy = Policy<string>
                .Handle<Exception>(ex => !(ex is OperationCanceledException))
                .WaitAndRetryAsync(opts.RetryCount, i => TimeSpan.FromSeconds(Math.Pow(2, i)));

            // Circuit breaker (typed)
            var circuitPolicy = Policy<string>
                .Handle<Exception>(ex => !(ex is OperationCanceledException))
                .CircuitBreakerAsync(opts.CircuitExceptionsAllowedBeforeBreaking, opts.CircuitDuration,
                    onBreak: (ex, ts) => { /* optional hooks */ },
                    onReset: () => { /* optional hooks */ });

            var circuitBreakerPolicy = (AsyncCircuitBreakerPolicy<string>)circuitPolicy;

            // Bulkhead (typed) - returns AsyncBulkheadPolicy<string> which implements IAsyncPolicy<string>
            var bulkheadPolicy = Policy.BulkheadAsync<string>(opts.BulkheadMaxParallelization, opts.BulkheadMaxQueuingActions, onBulkheadRejectedAsync: ctx =>
            {
                return Task.CompletedTask;
            });

            // Fallback - safe textual JSON result when everything fails
            var fallbackPolicy = Policy<string>.Handle<Exception>().FallbackAsync(
                fallbackValue: JsonConvert.SerializeObject(new { ok = false, error = "Tool execution unavailable (fallback)." }),
                onFallbackAsync: (ex, ctx) => Task.CompletedTask);

            // Wrap policies (order: fallback -> bulkhead -> circuit -> retry -> timeout)
            // All are typed IAsyncPolicy<string>, so we can wrap them directly.
            var toolPolicy = Policy.WrapAsync(fallbackPolicy, bulkheadPolicy, circuitBreakerPolicy, retryPolicy, timeoutPolicy);

            // Register provider for DI for diagnostics and also register the policy itself.
            services.AddSingleton(new ToolExecutionPolicyProvider(toolPolicy, circuitBreakerPolicy));
            services.AddSingleton<IAsyncPolicy<string>>(toolPolicy);

            return services;
        }
    }

    public sealed class ToolExecutionPolicyOptions
    {
        // Tunables (defaults chosen conservatively)
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);
        public int RetryCount { get; set; } = 1;
        public int BulkheadMaxParallelization { get; set; } = 4;
        public int BulkheadMaxQueuingActions { get; set; } = 8;
        public int CircuitExceptionsAllowedBeforeBreaking { get; set; } = 3;
        public TimeSpan CircuitDuration { get; set; } = TimeSpan.FromSeconds(30);
    }
}