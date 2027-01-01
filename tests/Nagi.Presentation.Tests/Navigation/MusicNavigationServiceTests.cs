using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Navigation;

public class MusicNavigationServiceTests
{
    private readonly ILibraryReader _library = Substitute.For<ILibraryReader>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();
    private readonly IExternalLauncher _launcher = Substitute.For<IExternalLauncher>();
    private readonly MusicNavigationService _service;

    public MusicNavigationServiceTests()
    {
        _service = new MusicNavigationService(_library, _navigation, _launcher, NullLogger<MusicNavigationService>.Instance);
    }

    [Fact]
    public async Task ShowInFolder_OnlyOpensLocalSongs()
    {
        await _service.ShowInFolderAsync(new Song { FilePath = "server/track.flac", RemoteId = "track" });
        await _service.ShowInFolderAsync(new Song { FilePath = "music/track.flac" });

        await _launcher.Received(1).ShowInFolderAsync("music/track.flac");
        await _launcher.DidNotReceive().ShowInFolderAsync("server/track.flac");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArtistLinksWithoutLoadedArtists_ResolvePrimaryOrRequestedArtist(bool namedRequest)
    {
        var primary = new Artist { Name = "Primary" };
        var guest = new Artist { Name = "Guest" };
        var song = new Song { SongArtists = [new SongArtist { ArtistId = primary.Id }] };
        _library.GetArtistsForSongAsync(song.Id).Returns(new[] { primary, guest });

        await _service.OpenArtistAsync(new ArtistNavigationRequest { Song = song, ArtistName = namedRequest ? "guest" : null });

        var expectedId = namedRequest ? guest.Id : primary.Id;
        _navigation.Received(1).NavigateTo(new ArtistViewNavigationParameter(expectedId));
        await _library.DidNotReceive().GetSongByIdAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task QueueCredits_NavigateByIdEvenWhenNamesMatch()
    {
        var lead = new Artist { Name = "Same name" };
        var guest = new Artist { Name = "Same name" };
        var song = new Song
        {
            SongArtists = [new() { Artist = guest, Order = 1 }, new() { Artist = lead, Order = 0 }]
        };
        var entry = new QueueEntry(song, 1);

        await _service.OpenArtistAsync(entry.Credits[1].Target);

        _navigation.Received(1).NavigateTo(new ArtistViewNavigationParameter(guest.Id));
        await _library.DidNotReceive().GetArtistsForSongAsync(Arg.Any<Guid>());
        await _library.DidNotReceive().GetArtistByNameAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task NamedArtistMissingFromSong_UsesGlobalLookupRatherThanPrimaryArtist()
    {
        var primary = new Artist { Name = "Primary" };
        var requested = new Artist { Name = "Requested" };
        var song = new Song { SongArtists = [new SongArtist { Artist = primary }] };
        _library.GetArtistByNameAsync(requested.Name).Returns(requested);

        await _service.OpenArtistAsync(new ArtistNavigationRequest { Song = song, ArtistName = requested.Name });

        _navigation.Received(1).NavigateTo(new ArtistViewNavigationParameter(requested.Id));
        await _library.DidNotReceive().GetArtistsForSongAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task SongWithAlbumId_DoesNotReloadSongBeforeNavigation()
    {
        var song = new Song { AlbumId = Guid.NewGuid() };

        await _service.OpenAlbumAsync(song);

        _navigation.Received(1).NavigateTo(new AlbumViewNavigationParameter(song.AlbumId.Value));
        await _library.DidNotReceive().GetSongByIdAsync(Arg.Any<Guid>());
    }
}
