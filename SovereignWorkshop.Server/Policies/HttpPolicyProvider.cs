// Language: csharp
using System;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace SovereignWorkshop.Server.Policies
{
    public static class HttpResiliencePolicies
    {
        public static IServiceCollection AddHttpResiliencePolicies(this IServiceCollection services)
        {
            // Retrieve policy (fast path)
            var retrieveTimeout = Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(8));
            var retrieveRetry = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .Or<TimeoutRejectedException>()
                .WaitAndRetryAsync(2, retryAttempt => TimeSpan.FromMilliseconds(200 * Math.Pow(2, retryAttempt - 1)));
            var retrieveCircuit = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .Or<TimeoutRejectedException>()
                .CircuitBreakerAsync(3, TimeSpan.FromSeconds(30));

            var retrievePolicy = Policy.WrapAsync(retrieveRetry, retrieveCircuit, retrieveTimeout);

            // Intake policy (background path)
            var intakeTimeout = Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(30));
            var intakeRetry = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .Or<TimeoutRejectedException>()
                .WaitAndRetryAsync(1, retryAttempt => TimeSpan.FromSeconds(1));
            var intakeCircuit = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .Or<TimeoutRejectedException>()
                .CircuitBreakerAsync(5, TimeSpan.FromSeconds(60));

            var intakePolicy = Policy.WrapAsync(intakeRetry, intakeCircuit, intakeTimeout);

            // Register named policies so they can be applied by name (or register as singletons)
            services.AddSingleton(retrievePolicy);
            services.AddSingleton(intakePolicy);

            // Register a general IAsyncPolicy<HttpResponseMessage> for legacy usages
            var generalTimeout = Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(30));
            var generalRetry = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .Or<TimeoutRejectedException>()
                .WaitAndRetryAsync(3, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)));
            var generalCircuit = Policy<HttpResponseMessage>
                .Handle<HttpRequestException>()
                .Or<TimeoutRejectedException>()
                .CircuitBreakerAsync(5, TimeSpan.FromSeconds(60));
            var generalPolicy = Policy.WrapAsync(generalRetry, generalCircuit, generalTimeout);
            services.AddSingleton<IAsyncPolicy<HttpResponseMessage>>(generalPolicy);

            return services;
        }
    }
}