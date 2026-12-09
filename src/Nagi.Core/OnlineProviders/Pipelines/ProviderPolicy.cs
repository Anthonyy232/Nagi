namespace Nagi.Core.OnlineProviders.Pipelines;

public sealed record ChannelPolicy
{
    public required int PermitsPerWindow { get; init; }

    public TimeSpan Window { get; init; } = TimeSpan.FromSeconds(1);

    public required int MaxConcurrent { get; init; }

    public int MaxRetries { get; init; } = 3;

    public TimeSpan BaseRetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromMinutes(1);
}

public sealed record ProviderPolicy
{
    public required string ProviderId { get; init; }

    public required ChannelPolicy Channel { get; init; }

    public CircuitBreakerSettings CircuitBreaker { get; init; } = new();
}

public sealed record CircuitBreakerSettings
{
    public int MinimumThroughput { get; init; } = 3;

    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(60);

    public double FailureRatio { get; init; } = 1.0;

    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromMinutes(10);
}
