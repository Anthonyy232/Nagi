using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.OnlineProviders.Pipelines;

namespace Nagi.Core.Tests.Utils;

internal static class TestProviderPipeline
{
    private const int ConcurrencyLimit = 4;

    public static ProviderPipelineProvider Build(string providerId) =>
        new(
            new[]
            {
                new ProviderPolicy
                {
                    ProviderId = providerId,
                    Channel = new ChannelPolicy
                    {
                        PermitsPerWindow = 1000,
                        Window = TimeSpan.FromSeconds(1),
                        MaxConcurrent = ConcurrencyLimit,
                        MaxRetries = 0,
                    },
                },
            },
            NullLogger<ProviderPipelineProvider>.Instance);

    public static async Task RunWhileQueuedAsync(ProviderPipelineProvider pipelines, string providerId,
        Func<Task> send, Action whileQueued)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockers = Enumerable.Range(0, ConcurrencyLimit).Select(_ => pipelines.ExecuteAsync(providerId, async ct =>
        {
            await release.Task.WaitAsync(ct);
            return new HttpResponseMessage();
        })).ToArray();

        var queued = send();
        whileQueued();
        release.SetResult();
        foreach (var blocker in blockers) (await blocker).Dispose();
        await queued;
    }
}
