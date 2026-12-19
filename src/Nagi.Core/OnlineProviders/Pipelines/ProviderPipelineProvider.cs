using System.Net;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace Nagi.Core.OnlineProviders.Pipelines;

public sealed class ProviderPipelineProvider : IAsyncDisposable
{
    private readonly ILogger<ProviderPipelineProvider> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Lazy<ProviderEntry>> _providers;
    private readonly Lock _initialization = new();
    private bool _disposed;
    // TokenBucketRateLimiter owns a background replenishment timer; we must dispose every
    // instance we created or the timers leak past the singleton's lifetime.
    private readonly List<TokenBucketRateLimiter> _rateLimiters = new();

    public ProviderPipelineProvider(
        IEnumerable<ProviderPolicy> policies,
        ILogger<ProviderPipelineProvider> logger,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _providers = policies.ToDictionary(p => p.ProviderId,
            p => new Lazy<ProviderEntry>(() => BuildEntry(p)), StringComparer.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_initialization)
        {
            if (_disposed) return;
            _disposed = true;
        }

        foreach (var limiter in _rateLimiters)
        {
            await limiter.DisposeAsync().ConfigureAwait(false);
        }
        _rateLimiters.Clear();
    }

    public ValueTask<HttpResponseMessage> ExecuteAsync(
        string providerId,
        Func<CancellationToken, ValueTask<HttpResponseMessage>> httpCall,
        CancellationToken cancellationToken = default)
    {
        if (!_providers.TryGetValue(providerId, out var provider))
            throw new InvalidOperationException(
                $"Provider '{providerId}' is not registered with the pipeline provider.");

        ProviderEntry entry;
        lock (_initialization)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            entry = provider.Value;
        }

        return entry.ChannelPipeline.ExecuteAsync(
            static (state, ct) => state.CircuitBreakerPipeline.ExecuteAsync(state.httpCall, ct),
            (entry.CircuitBreakerPipeline, httpCall),
            cancellationToken);
    }

    public bool IsCircuitOpen(string providerId)
        => _providers.TryGetValue(providerId, out var provider) && provider.IsValueCreated
           && provider.Value.CircuitBreakerStateProvider.CircuitState
               is CircuitState.Open or CircuitState.Isolated;

    private ProviderEntry BuildEntry(ProviderPolicy policy)
    {
        var stateProvider = new CircuitBreakerStateProvider();

        var breakerPipeline = new ResiliencePipelineBuilder<HttpResponseMessage> { TimeProvider = _timeProvider }
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                MinimumThroughput = policy.CircuitBreaker.MinimumThroughput,
                SamplingDuration = policy.CircuitBreaker.SamplingDuration,
                FailureRatio = policy.CircuitBreaker.FailureRatio,
                BreakDuration = policy.CircuitBreaker.BreakDuration,
                ShouldHandle = TransientNetworkPredicate()
                    .HandleResult(static r => IsCircuitTrippingFailure(r)),
                StateProvider = stateProvider,
                OnOpened = args =>
                {
                    _logger.LogWarning(
                        "Circuit breaker for provider '{ProviderId}' OPENED for {BreakDuration}. Outcome: {Outcome}",
                        policy.ProviderId, args.BreakDuration, DescribeOutcome(args.Outcome));
                    return ValueTask.CompletedTask;
                },
                OnClosed = args =>
                {
                    _logger.LogInformation(
                        "Circuit breaker for provider '{ProviderId}' CLOSED.", policy.ProviderId);
                    return ValueTask.CompletedTask;
                },
                OnHalfOpened = _ =>
                {
                    _logger.LogInformation(
                        "Circuit breaker for provider '{ProviderId}' HALF-OPEN; trying one request.",
                        policy.ProviderId);
                    return ValueTask.CompletedTask;
                },
            })
            .Build();

        var channelPipeline = BuildChannelPipeline(policy.ProviderId, policy.Channel);
        return new ProviderEntry(breakerPipeline, stateProvider, channelPipeline);
    }

    private ResiliencePipeline<HttpResponseMessage> BuildChannelPipeline(
        string providerId, ChannelPolicy channelPolicy)
    {
        var builder = new ResiliencePipelineBuilder<HttpResponseMessage> { TimeProvider = _timeProvider };

        // Polly requires MaxRetryAttempts >= 1; omit the strategy to disable retries.
        if (channelPolicy.MaxRetries > 0)
        {
            builder.AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = channelPolicy.MaxRetries,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = channelPolicy.BaseRetryDelay,
                MaxDelay = channelPolicy.MaxRetryDelay,
                ShouldHandle = TransientNetworkPredicate()
                    .HandleResult(static r => HttpStatusClassification.IsTransient(r.StatusCode)),
                DelayGenerator = args =>
                {
                    if (args.Outcome.Result is { } resp &&
                        resp.StatusCode == HttpStatusCode.TooManyRequests &&
                        TryGetRetryAfter(resp, out var retryAfter))
                    {
                        var clamped = retryAfter > channelPolicy.MaxRetryDelay
                            ? channelPolicy.MaxRetryDelay
                            : retryAfter;
                        return ValueTask.FromResult<TimeSpan?>(clamped);
                    }
                    return ValueTask.FromResult<TimeSpan?>(null);
                },
                OnRetry = args =>
                {
                    _logger.LogDebug(
                        "Retry {Attempt}/{Max} for provider '{ProviderId}'. Delay: {Delay}. Outcome: {Outcome}",
                        args.AttemptNumber + 1, channelPolicy.MaxRetries,
                        providerId, args.RetryDelay,
                        DescribeOutcome(args.Outcome));
                    return ValueTask.CompletedTask;
                },
            });
        }

        builder.AddConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = channelPolicy.MaxConcurrent,
            QueueLimit = int.MaxValue,
        });

        // Real time only: no TimeProvider hook, and even manual TryReplenish counts Stopwatch time.
        var tokenBucket = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = channelPolicy.PermitsPerWindow,
            TokensPerPeriod = channelPolicy.PermitsPerWindow,
            ReplenishmentPeriod = channelPolicy.Window,
            QueueLimit = channelPolicy.MaxConcurrent,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true,
        });
        _rateLimiters.Add(tokenBucket);

        builder.AddRateLimiter(tokenBucket);

        return builder.Build();
    }

    private static PredicateBuilder<HttpResponseMessage> TransientNetworkPredicate()
        => new PredicateBuilder<HttpResponseMessage>()
            .Handle<HttpRequestException>()
            .Handle<IOException>()
            .Handle<System.Net.Sockets.SocketException>();

    private static bool IsCircuitTrippingFailure(HttpResponseMessage response)
        => HttpStatusClassification.IsTransient(response.StatusCode)
           || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private bool TryGetRetryAfter(HttpResponseMessage response, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        var header = response.Headers.RetryAfter;
        if (header is not null)
        {
            if (header.Delta is { } delta)
            {
                retryAfter = delta;
                return true;
            }
            if (header.Date is { } date)
            {
                var diff = date - _timeProvider.GetUtcNow();
                if (diff > TimeSpan.Zero)
                {
                    retryAfter = diff;
                    return true;
                }
            }
        }

        // ListenBrainz uses X-RateLimit-Reset-In (seconds) instead of Retry-After.
        if (response.Headers.TryGetValues("X-RateLimit-Reset-In", out var values))
        {
            foreach (var v in values)
            {
                if (int.TryParse(v, out var seconds) && seconds > 0)
                {
                    retryAfter = TimeSpan.FromSeconds(seconds);
                    return true;
                }
            }
        }

        return false;
    }

    private static string DescribeOutcome(Outcome<HttpResponseMessage> outcome)
    {
        if (outcome.Exception is { } ex) return $"exception={ex.GetType().Name}";
        if (outcome.Result is { } result) return $"status={(int)result.StatusCode} {result.StatusCode}";
        return "no result";
    }

    private sealed record ProviderEntry(
        ResiliencePipeline<HttpResponseMessage> CircuitBreakerPipeline,
        CircuitBreakerStateProvider CircuitBreakerStateProvider,
        ResiliencePipeline<HttpResponseMessage> ChannelPipeline);
}
