using AwesomeAssertions;
using Nagi.Core.OnlineProviders;
using Xunit;

namespace Nagi.Core.Tests.OnlineProviders;

public class ServiceProviderIdsTests
{
    [Fact]
    public void EveryProviderId_KeepsTheIdSavedWithTheUsersProviderOrder()
    {
        ServiceProviderIds.LrcLib.Should().Be("lrclib");
        ServiceProviderIds.NetEase.Should().Be("netease");
        ServiceProviderIds.MusicBrainz.Should().Be("musicbrainz");
        ServiceProviderIds.TheAudioDb.Should().Be("theaudiodb");
        ServiceProviderIds.FanartTv.Should().Be("fanarttv");
        ServiceProviderIds.Deezer.Should().Be("deezer");
        ServiceProviderIds.Wikipedia.Should().Be("wikipedia");
        ServiceProviderIds.CoverArtArchive.Should().Be("coverartarchive");
        ServiceProviderIds.AppleMusic.Should().Be("applemusic");
        ServiceProviderIds.ListenBrainz.Should().Be("listenbrainz");
    }
}
