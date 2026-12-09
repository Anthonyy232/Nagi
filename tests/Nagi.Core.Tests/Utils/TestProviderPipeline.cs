using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.OnlineProviders.Pipelines;

namespace Nagi.Core.Tests.Utils;

internal static class TestProviderPipeline
{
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
                        MaxConcurrent = 4,
                        MaxRetries = 0,
                    },
                },
            },
            NullLogger<ProviderPipelineProvider>.Instance);
}
