using System.Reflection;
using AwesomeAssertions;
using Nagi.Core.OnlineProviders;
using Xunit;

namespace Nagi.Core.Tests.OnlineProviders;

public class ServiceProviderIdsTests
{
    [Fact]
    public void EveryProviderId_KeepsTheIdSavedWithTheUsersProviderOrder()
    {
        var ids = typeof(ServiceProviderIds).GetFields(BindingFlags.Public | BindingFlags.Static)
            .ToDictionary(field => field.Name, field => (string)field.GetRawConstantValue()!);

        ids.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [nameof(ServiceProviderIds.LrcLib)] = "lrclib",
            [nameof(ServiceProviderIds.NetEase)] = "netease",
            [nameof(ServiceProviderIds.MusicBrainz)] = "musicbrainz",
            [nameof(ServiceProviderIds.TheAudioDb)] = "theaudiodb",
            [nameof(ServiceProviderIds.FanartTv)] = "fanarttv",
            [nameof(ServiceProviderIds.Deezer)] = "deezer",
            [nameof(ServiceProviderIds.Wikipedia)] = "wikipedia",
            [nameof(ServiceProviderIds.CoverArtArchive)] = "coverartarchive",
            [nameof(ServiceProviderIds.AppleMusic)] = "applemusic",
            [nameof(ServiceProviderIds.ListenBrainz)] = "listenbrainz",
        });
    }
}
