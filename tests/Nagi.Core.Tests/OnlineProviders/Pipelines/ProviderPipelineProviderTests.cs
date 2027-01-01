using System.Net;
using System.Net.Http.Headers;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.OnlineProviders.Pipelines;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Xunit;

namespace Nagi.Core.Tests.OnlineProviders.Pipelines;

public class ProviderPipelineProviderTests
{
    private readonly NullLogger<ProviderPipelineProvider> _logger = NullLogger<ProviderPipelineProvider>.Instance;
    private readonly FakeTimeProvider _time = new();

    private static ChannelPolicy ApiPolicy(int rps = 100, int concurrency = 8, int retries = 0) => new()
    {
        PermitsPerWindow = rps,
        MaxConcurrent = concurrency,
        MaxRetries = retries,
        BaseRetryDelay = TimeSpan.Zero,
    };

    private static ProviderPolicy Policy(
        string id,
        ChannelPolicy? channel = null,
        CircuitBreakerSettings? breaker = null) => new()
        {
            ProviderId = id,
            Channel = channel ?? ApiPolicy(),
            CircuitBreaker = breaker ?? new CircuitBreakerSettings(),
        };

    private ProviderPipelineProvider Build(params ProviderPolicy[] policies)
        => new(policies, _logger, _time);

    private static HttpResponseMessage Resp(HttpStatusCode code) => new(code);

    [Fact]
    public async Task ExecuteAsync_UnknownProvider_Throws()
    {
        await using var sut = Build(Policy("p"));

        var act = async () => await sut.ExecuteAsync("nope", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK)));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not registered*");
    }

    [Fact]
    public async Task UnusedProvider_IsNotInitializedByStatusChecksOrShutdown()
    {
        var sut = Build(Policy("active"), Policy("unused", ApiPolicy(rps: 0)));
        sut.IsCircuitOpen("unused").Should().BeFalse();
        using var response = await sut.ExecuteAsync("active", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK)));
        response.IsSuccessStatusCode.Should().BeTrue();

        await sut.DisposeAsync();
        var request = async () => await sut.ExecuteAsync("unused", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK)));
        await request.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task RateLimiter_SharedBySimultaneousFirstRequests_QueuesCallsBeyondPermitsPerWindow()
    {
        var sut = Build(Policy("p", channel: ApiPolicy(rps: 2) with { Window = TimeSpan.FromHours(1) }));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRequests = Enumerable.Range(0, 3).Select(async _ =>
        {
            await start.Task;
            return sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK))).AsTask();
        }).ToArray();
        start.SetResult();
        var calls = await Task.WhenAll(firstRequests);
        var pending = calls.Single(call => !call.IsCompleted);
        foreach (var call in calls.Where(call => call.IsCompleted)) (await call).Dispose();

        await sut.DisposeAsync();
        var queued = () => pending;
        await queued.Should().ThrowAsync<RateLimiterRejectedException>();
    }

    [Fact]
    public async Task ConcurrencyLimiter_BoundsInFlightRequests()
    {
        var inFlight = 0;
        var maxObserved = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var atCapacity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sut = Build(Policy("p", channel: ApiPolicy(rps: 100, concurrency: 2)));

        var tasks = Enumerable.Range(0, 5).Select(_ => sut.ExecuteAsync("p", async ct =>
            {
                var current = Interlocked.Increment(ref inFlight);
                int observed;
                do
                {
                    observed = maxObserved;
                    if (current <= observed) break;
                } while (Interlocked.CompareExchange(ref maxObserved, current, observed) != observed);

                if (current == 2) atCapacity.TrySetResult();

                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                Interlocked.Decrement(ref inFlight);
                return Resp(HttpStatusCode.OK);
            }).AsTask()).ToArray();

        try
        {
            await atCapacity.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            gate.SetResult();
            var responses = await Task.WhenAll(tasks);
            foreach (var response in responses) response.Dispose();
        }

        maxObserved.Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public async Task Retry_OnTransient5xx_RetriesAndEventuallySucceeds()
    {
        var attempt = 0;
        await using var sut = Build(Policy("p", channel: ApiPolicy(retries: 3)));
        var responseBodies = new List<MemoryStream>();

        using var response = await sut.ExecuteAsync("p", _ =>
        {
            attempt++;
            var attemptResponse = attempt < 3
                ? Resp(HttpStatusCode.ServiceUnavailable)
                : Resp(HttpStatusCode.OK);
            var body = new MemoryStream([1, 2, 3]);
            responseBodies.Add(body);
            attemptResponse.Content = new StreamContent(body);
            return ValueTask.FromResult(attemptResponse);
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        attempt.Should().Be(3);
        responseBodies.Select(body => body.CanRead).Should().Equal(false, false, true);
    }

    [Fact]
    public async Task Retry_DoesNotRetryNonTransient4xx()
    {
        var attempt = 0;
        await using var sut = Build(Policy("p", channel: ApiPolicy(retries: 3)));

        using var response = await sut.ExecuteAsync("p", _ =>
        {
            attempt++;
            return ValueTask.FromResult(Resp(HttpStatusCode.NotFound));
        });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        attempt.Should().Be(1);
    }

    [Fact]
    public Task Retry_HonorsRetryAfterDeltaOn429()
        => AssertRetryWaitsAsync(
            ApiPolicy(retries: 1),
            r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)),
            TimeSpan.FromSeconds(30));

    [Fact]
    public Task Retry_HonorsRetryAfterDateOn429()
        => AssertRetryWaitsAsync(
            ApiPolicy(retries: 1),
            r => r.Headers.RetryAfter = new RetryConditionHeaderValue(_time.GetUtcNow().AddSeconds(30)),
            TimeSpan.FromSeconds(30));

    [Fact]
    public Task Retry_HonorsXRateLimitResetInHeaderOn429()
        => AssertRetryWaitsAsync(
            ApiPolicy(retries: 1),
            r => r.Headers.Add("X-RateLimit-Reset-In", "30"),
            TimeSpan.FromSeconds(30));

    [Fact]
    public Task Retry_ClampsALongRetryAfterToMaxRetryDelay()
        => AssertRetryWaitsAsync(
            ApiPolicy(retries: 1) with { MaxRetryDelay = TimeSpan.FromSeconds(20) },
            r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1)),
            TimeSpan.FromSeconds(20));

    private async Task AssertRetryWaitsAsync(
        ChannelPolicy channel, Action<HttpResponseMessage> addRetryHeader, TimeSpan expectedDelay)
    {
        var attempt = 0;
        await using var sut = Build(Policy("p", channel: channel));

        var call = sut.ExecuteAsync("p", _ =>
        {
            attempt++;
            if (attempt > 1) return ValueTask.FromResult(Resp(HttpStatusCode.OK));
            var rateLimited = Resp(HttpStatusCode.TooManyRequests);
            addRetryHeader(rateLimited);
            return ValueTask.FromResult(rateLimited);
        }).AsTask();

        _time.Advance(expectedDelay - TimeSpan.FromTicks(1));
        call.IsCompleted.Should().BeFalse();
        attempt.Should().Be(1);

        _time.Advance(TimeSpan.FromTicks(1));
        using var response = await call.WaitAsync(TimeSpan.FromSeconds(10));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        attempt.Should().Be(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task CircuitBreaker_TripsAfterConsecutiveFailures(HttpStatusCode statusCode)
    {
        await using var sut = Build(Policy("p", channel: ApiPolicy(retries: 0), breaker: new CircuitBreakerSettings
        {
            MinimumThroughput = 3,
            SamplingDuration = TimeSpan.FromSeconds(30),
            FailureRatio = 1.0,
            BreakDuration = TimeSpan.FromMinutes(5),
        }));

        for (var i = 0; i < 3; i++)
        {
            using var response = await sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(statusCode)));
            response.StatusCode.Should().Be(statusCode);
        }

        sut.IsCircuitOpen("p").Should().BeTrue();

        var act = async () => await sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK)));
        await act.Should().ThrowAsync<BrokenCircuitException>();
    }

    [Fact]
    public async Task CircuitBreaker_AfterBreakDuration_ClosesOnASuccessfulTrial()
    {
        var breakDuration = TimeSpan.FromMinutes(5);
        await using var sut = Build(Policy("p", channel: ApiPolicy(retries: 0), breaker: new CircuitBreakerSettings
        {
            MinimumThroughput = 3,
            FailureRatio = 1.0,
            BreakDuration = breakDuration,
        }));
        for (var i = 0; i < 3; i++)
        {
            using var failedResponse = await sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(HttpStatusCode.InternalServerError)));
        }

        _time.Advance(breakDuration - TimeSpan.FromTicks(1));
        var early = async () => await sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK)));
        await early.Should().ThrowAsync<BrokenCircuitException>();

        _time.Advance(TimeSpan.FromTicks(1));
        using (var trial = await sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK))))
        {
            trial.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var failure = await sut.ExecuteAsync("p", _ => ValueTask.FromResult(Resp(HttpStatusCode.InternalServerError)));
        sut.IsCircuitOpen("p").Should().BeFalse();
    }

    [Fact]
    public async Task CircuitBreaker_IndependentAcrossDifferentProviders()
    {
        await using var sut = Build(
            Policy("p1", breaker: new CircuitBreakerSettings { MinimumThroughput = 3, FailureRatio = 1.0 }),
            Policy("p2", breaker: new CircuitBreakerSettings { MinimumThroughput = 3, FailureRatio = 1.0 }));

        for (var i = 0; i < 3; i++)
        {
            using var failedResponse = await sut.ExecuteAsync("p1", _ => ValueTask.FromResult(Resp(HttpStatusCode.InternalServerError)));
        }

        sut.IsCircuitOpen("p1").Should().BeTrue();
        sut.IsCircuitOpen("p2").Should().BeFalse();

        using var response = await sut.ExecuteAsync("p2", _ => ValueTask.FromResult(Resp(HttpStatusCode.OK)));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ExceptionFromHttpCall_BubblesAndCountsAsBreakerFailure()
    {
        await using var sut = Build(Policy("p", channel: ApiPolicy(retries: 0), breaker: new CircuitBreakerSettings
        {
            MinimumThroughput = 3,
            SamplingDuration = TimeSpan.FromSeconds(30),
            FailureRatio = 1.0,
            BreakDuration = TimeSpan.FromMinutes(5),
        }));

        for (var i = 0; i < 3; i++)
        {
            var act = async () => await sut.ExecuteAsync("p", _ => throw new HttpRequestException("network down"));
            await act.Should().ThrowAsync<HttpRequestException>();
        }

        sut.IsCircuitOpen("p").Should().BeTrue();
    }
}
