using AwesomeAssertions;
using Nagi.Core.Playback;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public class PlaybackMixBuilderTests
{
    [Fact]
    public void Variety_SpacesArtistsAndIncludesEachTrackOnce()
    {
        var songs = Enumerable.Range(0, 12).Select(i => new MixCandidate(Guid.NewGuid(), $"Artist {i % 3}",
            TimeSpan.FromMinutes(3).Ticks)).ToArray();

        var result = PlaybackMixBuilder.Build(songs.Concat(songs), ShuffleMode.MoreVariety, random: new Random(2));

        result.Should().BeEquivalentTo(songs.Select(s => s.Id));
        var artists = result.Select(id => songs.Single(s => s.Id == id).Artist).ToArray();
        artists.Zip(artists.Skip(1)).Should().OnlyContain(pair => pair.First != pair.Second);
    }

    [Theory]
    [InlineData(7, 0, 0, 6)]
    [InlineData(7, 2, 1, 3)]
    [InlineData(5, 3, 1, 0)]
    [InlineData(4, 4, 4, 0)]
    public void Variety_OnlyRepeatsAnArtistWhenUnavoidable(int lead, int second, int third, int adjacent)
    {
        var tracks = new[] { lead, second, third }.SelectMany((count, artist) => Enumerable.Range(0, count)
            .Select(i => new MixCandidate(Guid.NewGuid(), $"{(i % 2 == 0 ? "Artist" : "ARTIST")} {artist}", 1)))
            .ToDictionary(song => song.Id);

        var order = PlaybackMixBuilder.Build(tracks.Values, ShuffleMode.MoreVariety, random: new Random(42));

        order.Should().BeEquivalentTo(tracks.Keys);
        var artists = order.Select(id => tracks[id].Artist).ToArray();
        artists.Zip(artists.Skip(1)).Count(pair => StringComparer.OrdinalIgnoreCase.Equals(pair.First, pair.Second))
            .Should().Be(adjacent);
    }

    [Fact]
    public void TimedVariety_SpacesArtistsUsingOnlyTracksThatFitTheMix()
    {
        MixCandidate[] songs = [
            new(Guid.NewGuid(), "A", 1),
            new(Guid.NewGuid(), "A", 1),
            new(Guid.NewGuid(), "B", 1),
            new(Guid.NewGuid(), "B", 0),
            new(Guid.NewGuid(), "B", 4)
        ];

        var order = PlaybackMixBuilder.Build(songs, ShuffleMode.MoreVariety, TimeSpan.FromTicks(3), new Random(0));

        order.Should().BeEquivalentTo(songs.Take(3).Select(song => song.Id));
        order[1].Should().Be(songs[2].Id);
    }

    [Fact]
    public void TimedVariety_SkippedTracksDoNotSeparateRepeatedArtists()
    {
        var songs = new[] { "A", "A", "A", "B", "B", "C" }.Select(artist =>
            new MixCandidate(Guid.NewGuid(), artist, TimeSpan.FromMinutes(artist == "B" ? 3 : 1).Ticks))
            .ToDictionary(song => song.Id);

        var order = PlaybackMixBuilder.Build(songs.Values, ShuffleMode.MoreVariety, TimeSpan.FromMinutes(3), new Random(2));

        order.Select(id => songs[id].Artist).Should().Equal("A", "C", "A");
    }

    [Fact]
    public void TimedMix_SkipsUnknownAndOversizedTracksAndUsesWholeSongsWithinBudget()
    {
        MixCandidate[] songs = [
            new(Guid.NewGuid(), "A", 0),
            new(Guid.NewGuid(), "A", -1),
            new(Guid.NewGuid(), "A", TimeSpan.FromMinutes(20).Ticks),
            new(Guid.NewGuid(), "A", TimeSpan.FromMinutes(3).Ticks),
            new(Guid.NewGuid(), "B", TimeSpan.FromMinutes(2).Ticks)
        ];

        PlaybackMixBuilder.Build(songs, ShuffleMode.Random, TimeSpan.FromMinutes(5))
            .Should().BeEquivalentTo(songs.Skip(3).Select(s => s.Id));
    }
}
