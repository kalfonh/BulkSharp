using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace BulkSharp.Gateway.Configuration;

/// <summary>
/// Maps <see cref="BulkSharpGatewayOptions"/> onto the standard resilience pipeline of each
/// backend <see cref="HttpClient"/>.
/// </summary>
internal static class GatewayResilience
{
    // Polly limits, checked up front so a bad value fails at startup with a clear message
    // instead of at the first backend call.
    internal static readonly TimeSpan MinHttpTimeout = TimeSpan.FromMilliseconds(10);
    internal static readonly TimeSpan MaxHttpTimeout = TimeSpan.FromHours(12);
    internal static readonly TimeSpan MinBreakDuration = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan MaxBreakDuration = TimeSpan.FromDays(1);
    internal const int MinCircuitBreakerFailureThreshold = 2;

    internal static void Validate(BulkSharpGatewayOptions options)
    {
        if (options.HttpTimeout < MinHttpTimeout || options.HttpTimeout > MaxHttpTimeout)
            throw new ArgumentOutOfRangeException(nameof(options.HttpTimeout),
                $"HttpTimeout must be between {MinHttpTimeout} and {MaxHttpTimeout}.");

        if (options.HttpRetryCount < 0)
            throw new ArgumentOutOfRangeException(nameof(options.HttpRetryCount),
                "HttpRetryCount must be >= 0. Use 0 to turn retries off.");

        if (options.CircuitBreakerFailureThreshold < MinCircuitBreakerFailureThreshold)
            throw new ArgumentOutOfRangeException(nameof(options.CircuitBreakerFailureThreshold),
                $"CircuitBreakerFailureThreshold must be >= {MinCircuitBreakerFailureThreshold}.");

        if (options.CircuitBreakerBreakDuration < MinBreakDuration || options.CircuitBreakerBreakDuration > MaxBreakDuration)
            throw new ArgumentOutOfRangeException(nameof(options.CircuitBreakerBreakDuration),
                $"CircuitBreakerBreakDuration must be between {MinBreakDuration} and {MaxBreakDuration}.");
    }

    internal static void Apply(HttpStandardResilienceOptions resilience, BulkSharpGatewayOptions options)
    {
        // HttpTimeout bounds the whole call, as HttpClient.Timeout already does. Without this
        // the library's 10-second attempt timeout silently cut slow uploads short.
        resilience.TotalRequestTimeout.Timeout = options.HttpTimeout;
        resilience.AttemptTimeout.Timeout = options.HttpTimeout;

        // The breaker opens when, within the sampling window, at least
        // CircuitBreakerFailureThreshold attempts were made and every one of them failed.
        resilience.CircuitBreaker.MinimumThroughput = options.CircuitBreakerFailureThreshold;
        resilience.CircuitBreaker.FailureRatio = 1.0;
        resilience.CircuitBreaker.BreakDuration = options.CircuitBreakerBreakDuration;
        var minimumSampling = options.HttpTimeout * 2; // required by the standard pipeline
        if (resilience.CircuitBreaker.SamplingDuration < minimumSampling)
            resilience.CircuitBreaker.SamplingDuration = minimumSampling;

        // Only safe methods are retried. A retried POST /api/bulks can create the same
        // operation more than once, because the backend may have acted before it failed.
        var retryEnabled = options.HttpRetryCount > 0;
        if (retryEnabled)
            resilience.Retry.MaxRetryAttempts = options.HttpRetryCount;

        var shouldRetry = resilience.Retry.ShouldHandle;
        resilience.Retry.ShouldHandle = args =>
            retryEnabled && IsSafeMethod(args.Context.GetRequestMessage()?.Method)
                ? shouldRetry(args)
                : PredicateResult.False();
    }

    private static readonly System.Reflection.Assembly ResilienceAssembly = typeof(HttpStandardResilienceOptions).Assembly;

    /// <summary>
    /// Removes every resilience handler except the last one, which is the gateway's own:
    /// client defaults are applied before the gateway's per-client configuration. Handlers
    /// are matched by assembly because the handler type itself is marked experimental.
    /// </summary>
    internal static void KeepOnlyGatewayPipeline(IList<DelegatingHandler> handlers)
    {
        var gatewayPipeline = handlers.LastOrDefault(IsResilienceHandler);
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            if (IsResilienceHandler(handlers[i]) && !ReferenceEquals(handlers[i], gatewayPipeline))
                handlers.RemoveAt(i);
        }
    }

    private static bool IsResilienceHandler(DelegatingHandler handler)
        => handler.GetType().Assembly == ResilienceAssembly;

    internal static bool IsSafeMethod(HttpMethod? method) =>
        method == HttpMethod.Get || method == HttpMethod.Head
        || method == HttpMethod.Options || method == HttpMethod.Trace;
}
