using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Scrobbling;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests;

public class CoreServiceRegistrationTests
{
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IConfiguration>());
        services.AddSingleton(Substitute.For<IPathConfiguration>());
        services.AddSingleton(Substitute.For<ISettingsStore>());
        services.AddSingleton(Substitute.For<IAutoLaunchService>());
        var appInfo = new AppIdentity("Nagi", "2.7.0");
        services.AddSingleton(appInfo);
        services.AddSingleton(Substitute.For<ICredentialLockerService>());
        services.AddSingleton(Substitute.For<IDispatcherService>());
        services.AddSingleton(Substitute.For<IAudioPlayer>());
        services.AddSingleton(Substitute.For<ILoudnessAnalyzer>());
        services.AddSingleton(Substitute.For<ISystemMediaControls>());
        services.AddNagiCore();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public async Task AddNagiCore_SharesTheLibraryServicesTheirCollaboratorsUseDirectly()
    {
        await using var provider = BuildProvider();

        provider.GetRequiredService<ILibraryNotifier>().Should().BeSameAs(provider.GetRequiredService<LibraryNotifier>());
        provider.GetRequiredService<IPlaylistService>().Should().BeSameAs(provider.GetRequiredService<PlaylistService>());
    }

    [Fact]
    public async Task AddNagiCore_RegistersEveryListenSubmitter()
    {
        await using var provider = BuildProvider();

        var submitters = provider.GetServices<IListenSubmitter>().ToList();
        submitters.Should().HaveCount(3);
        submitters.Should().ContainSingle(s => s is LastFmScrobbler);
        submitters.Should().Contain(provider.GetRequiredService<ListenBrainzScrobblerService>());
        submitters.Should().Contain(provider.GetRequiredService<MusicServerService>());
    }

    [Theory]
    [InlineData("")]
    [InlineData(LastFmClient.HttpClientName)]
    [InlineData(ArtworkService.ImageHttpClientName)]
    [InlineData(MusicServerService.HttpClientName)]
    public async Task AddNagiCore_IdentifiesNagiOnceOnEveryHttpClient(string clientName)
    {
        await using var provider = BuildProvider();

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);

        client.DefaultRequestHeaders.UserAgent.ToString().Should().Be("Nagi/2.7.0 (+" + AppLinks.Repository + ")");
    }
}
