using AwesomeAssertions;
using Nagi.Core.Model;
using Nagi.Presentation.Lists;
using Xunit;

namespace Nagi.Presentation.Tests.Lists;

public class ArtistLinksTests
{
    [Fact]
    public void ArtistNames_KeepDenormalizedNameWhenRelationshipsAreNotLoaded_AndNavigateFromTheSong()
    {
        var song = new Song { SongArtists = [new SongArtist { ArtistId = Guid.NewGuid() }] };

        var links = ArtistLinks.GetLinks(song, null, "Earth, Wind & Fire");

        var link = links.Should().ContainSingle().Which;
        link.Name.Should().Be("Earth, Wind & Fire");
        link.Target.Song.Should().BeSameAs(song);
        link.Target.ArtistName.Should().BeNull();
        link.Target.ArtistId.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArtistNames_UseOrderedRelationshipsEvenBeforeDisplayNameArrives(bool album)
    {
        var first = new Artist { Name = "First" };
        var second = new Artist { Name = "Second" };
        var blank = new Artist { Name = " " };
        var song = new Song
        {
            SongArtists =
            [
                new SongArtist { Artist = second, Order = 2 },
                new SongArtist { Artist = blank, Order = 0 },
                new SongArtist { Artist = first, Order = 1 }
            ]
        };
        AlbumArtist[] albumArtists =
        [
            new() { Artist = second, Order = 2 },
            new() { Artist = blank, Order = 0 },
            new() { Artist = first, Order = 1 }
        ];

        var links = ArtistLinks.GetLinks(album ? null : song, album ? albumArtists : null, null);

        links.Select(link => link.Name).Should().Equal("First", "Second");
        links.Select(link => link.Target.ArtistId).Should().Equal(first.Id, second.Id);
        links.Should().OnlyContain(link => link.Target.Song == null);
    }
}
