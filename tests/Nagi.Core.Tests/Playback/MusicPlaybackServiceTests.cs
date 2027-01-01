using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Library;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public partial class MusicPlaybackServiceTests : IAsyncDisposable
{
    private readonly IAudioPlayer _audioPlayer;
    private readonly LibraryFakes _library;
    private readonly ILogger<MusicPlaybackService> _logger;
    private readonly IMetadataService _metadataService;
    private readonly IFileSystemService _fileSystem = Substitute.For<IFileSystemService>();
    private readonly IMusicServerService _musicServers = Substitute.For<IMusicServerService>();
    private readonly ISmartPlaylistService _smartPlaylists = Substitute.For<ISmartPlaylistService>();

    private readonly MusicPlaybackService _service;

    private readonly SettingsService _settingsService;
    private readonly IPlaybackStateStore _playbackStateStore = Substitute.For<IPlaybackStateStore>();

    private readonly ISystemMediaControls _mediaControls = Substitute.For<ISystemMediaControls>();
    private readonly FakeTimeProvider _clock = new();

    private readonly List<Song> _testSongs;

    public MusicPlaybackServiceTests()
    {
        _settingsService = TestSettings.Create();
        _audioPlayer = Substitute.For<IAudioPlayer>();
        _audioPlayer.PlayAsync().Returns((TimeSpan?)TimeSpan.Zero);
        _library = new LibraryFakes();
        _metadataService = Substitute.For<IMetadataService>();
        _logger = Substitute.For<ILogger<MusicPlaybackService>>();

        _playbackStateStore.LoadAsync().Returns((PlaybackState?)null);
        _library.Listening.MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>()).Returns(true);

        _service = CreateService();
        _service.ScrobbleEligibilityReached += () => _eligibilityEvents++;

        _testSongs = CreateTestSongs(5);

        foreach (var song in _testSongs)
        {
            _library.Reader.GetSongByIdAsync(song.Id).Returns(song);
        }
        _library.Reader.GetExistingSongIdsAsync(Arg.Any<IEnumerable<Guid>>()).Returns(call =>
            (IReadOnlySet<Guid>)call.Arg<IEnumerable<Guid>>().Intersect(Ids(_testSongs)).ToHashSet());
        _library.Reader.GetSongIdsByFilePathsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => new Guid?[call.Arg<IReadOnlyList<string>>().Count]);
        _library.Reader.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var ids = call.Arg<IEnumerable<Guid>>().ToHashSet();
            return (IReadOnlyDictionary<Guid, Song>)_testSongs.Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id);
        });
    }

    private MusicPlaybackService CreateService() => new(
        _settingsService, _playbackStateStore, _audioPlayer, _mediaControls,
        _library.Reader, _smartPlaylists, _library.Listening, _metadataService,
        _fileSystem, _musicServers, _logger, _clock);

    public ValueTask DisposeAsync() => _service.DisposeAsync();

    private static IEnumerable<Guid> Ids(IEnumerable<Song> songs) => songs.Select(song => song.Id);

    private static SongFileMetadata Extracted(SongFileMetadata metadata)
    {
        metadata.NormalizeTags(string.Empty, string.Empty);
        return metadata;
    }

    private static List<Song> CreateTestSongs(int count)
    {
        return Enumerable.Range(1, count)
            .Select(i => new Song { Id = Guid.NewGuid(), Title = $"Song {i}", FilePath = $"C:\\music\\song{i}.mp3" })
            .ToList();
    }

    [Fact]
    public async Task AddRangeToQueueAsync_WithRepeatedTracks_AddsEachTrackOnce()
    {
        await _service.InitializeAsync();
        await _service.AddRangeToQueueAsync([_testSongs[0].Id, _testSongs[1].Id]);
        await _service.AddRangeToQueueAsync([_testSongs[1].Id]);
        await _service.AddRangeToQueueAsync(new[]
            { _testSongs[0].Id, _testSongs[1].Id, _testSongs[2].Id, _testSongs[2].Id, Guid.Empty });

        _service.PlayOrder.Should().Equal(_testSongs.Take(3).Select(song => song.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlayAsync_WithDuplicateTracks_PreservesSelectedTrackAndUniqueQueue(bool shuffle)
    {
        await _service.InitializeAsync();
        await _service.SetShuffleAsync(shuffle);
        var first = _testSongs[0];
        var selected = _testSongs[1];

        await _service.PlayAsync(new[] { first.Id, Guid.Empty, first.Id, selected.Id }, startIndex: 3);

        _service.CurrentTrack.Should().BeSameAs(selected);
        if (shuffle) _service.PlayOrder.Should().Equal(selected.Id, first.Id);
        else _service.PlayOrder.Should().Equal(first.Id, selected.Id);
        await _service.SetShuffleAsync(false);
        _service.PlayOrder.Should().Equal(first.Id, selected.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveQueueItem_PreservesPlaybackAndSavedOrder(bool shuffle)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        await _service.SetShuffleAsync(shuffle);
        var current = _service.CurrentTrack!;
        var original = Ids(_testSongs).ToArray();
        var order = _service.PlayOrder.ToList();
        var others = order.Where(id => id != current.Id).ToList();
        var moved = others[^1];
        var before = others[0];
        order.Remove(moved);
        order.Insert(order.IndexOf(before), moved);
        _audioPlayer.ClearReceivedCalls();

        _service.MoveQueueItem(moved, before).Should().BeTrue();

        _service.PlayOrder.Should().Equal(order);
        _service.CurrentTrack.Should().BeSameAs(current);
        _service.UpcomingQueue[0].Should().Be(current.Id);
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
        await _audioPlayer.DidNotReceive().StopAsync();
        PlaybackState? saved = null;
        _playbackStateStore.SaveAsync(Arg.Do<PlaybackState>(s => saved = s)).Returns(Task.CompletedTask);
        await _service.SavePlaybackStateAsync();
        (shuffle ? saved!.ShuffledQueueTrackIds : saved!.PlaybackQueueTrackIds).Should().Equal(order);

        _service.MoveQueueItem(moved, null);
        _service.PlayOrder[^1].Should().Be(moved);
        if (shuffle)
        {
            await _service.SetShuffleAsync(false);
            _service.PlayOrder.Should().Equal(original);
        }
    }

    [Fact]
    public async Task UpcomingQueueAndNextTrack_FollowWhatNextPlays_IncludingTheWrapWhileRepeatingAll()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), _testSongs.Count - 1);

        _service.UpcomingQueue.Should().Equal(_testSongs[^1].Id);
        _service.NextTrackId.Should().BeNull();

        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);

        _service.UpcomingQueue.Should().Equal(Ids(_testSongs.TakeLast(1).Concat(_testSongs.SkipLast(1))));
        _service.NextTrackId.Should().Be(_testSongs[0].Id);
        await _service.NextAsync();
        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanGoNextAndPrevious_WhileStoppedAtAnEndOfTheQueue_AllowThePressThatReplaysTheSong(bool forward)
    {
        var song = forward ? _testSongs[^1] : _testSongs[0];
        await _service.PlayAsync(Ids(_testSongs), _testSongs.IndexOf(song));
        _service.CanGoNext.Should().Be(!forward);
        _mediaControls.ClearReceivedCalls();

        await _service.StopAsync();

        (forward ? _service.CanGoNext : _service.CanGoPrevious).Should().BeTrue();
        _mediaControls.Received().SetNavigationEnabled(true, true);
        await (forward ? _service.NextAsync() : _service.PreviousAsync());
        _service.CurrentTrack.Should().BeSameAs(song);
    }

    [Fact]
    public async Task PlayPause_WhileAStopIsStillUnloadingTheTrack_LoadsItAgain()
    {
        await _service.PlayAsync(Ids(_testSongs), 0);
        var unloading = new TaskCompletionSource();
        _audioPlayer.StopAsync().Returns(unloading.Task);
        var stop = _service.StopAsync();
        _audioPlayer.ClearReceivedCalls();

        var play = _service.PlayPauseAsync();
        unloading.SetResult();
        await Task.WhenAll(stop, play);

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[0]);
    }

    [Fact]
    public async Task PlayNextAsync_WithSeveralSongs_PlaysThemNextInTheOrderGiven()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));

        await _service.PlayNextAsync([_testSongs[4].Id, _testSongs[2].Id, _testSongs[3].Id]);

        _service.PlayOrder.Should().Equal(Ids([_testSongs[0], _testSongs[4], _testSongs[2], _testSongs[3], _testSongs[1]]));
    }

    [Fact]
    public async Task PlayNextAsync_WhenTheQueueIsUnchanged_DoesNotRaiseAnotherEvent()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var tracker = new EventTracker(_service);
        Guid[] selection = [_testSongs[4].Id, _testSongs[2].Id];

        await _service.PlayNextAsync(selection);
        await _service.PlayNextAsync(selection);
        await _service.PlayNextAsync([Guid.Empty, _testSongs[0].Id]);

        tracker.QueueChangedCount.Should().Be(1);
    }

    [Fact]
    public async Task MoveQueueItem_KeepsTheCurrentSongFirstInTheUpcomingQueue()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), 1);
        var current = _testSongs[1].Id;

        _service.MoveQueueItem(current, null).Should().BeFalse();
        _service.MoveQueueItem(_testSongs[3].Id, current).Should().BeFalse();

        _service.PlayOrder.Should().Equal(Ids(_testSongs));
    }

    [Fact]
    public async Task MoveQueueItem_ToTheEndOfAWrappingQueue_PlacesTheSongLastBeforeTheCurrentOneComesRound()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), 2);
        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);
        var moved = _testSongs[3].Id;

        _service.MoveQueueItem(moved, null).Should().BeTrue();

        _service.UpcomingQueue[^1].Should().Be(moved);
        _service.UpcomingQueue[0].Should().Be(_testSongs[2].Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveFromQueueAsync_AfterReorder_AdvancesInDisplayedOrder(bool shuffle)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        await _service.SetShuffleAsync(shuffle);
        var current = _service.CurrentTrack!.Id;
        var chosenNext = _testSongs[^1].Id;
        await _service.PlayNextAsync([chosenNext]);
        var expected = _service.PlayOrder.Where(id => id != current).ToArray();

        await _service.RemoveFromQueueAsync(current);

        _service.CurrentTrack!.Id.Should().Be(chosenNext);
        _service.PlayOrder.Should().Equal(expected);
    }

    [Fact]
    public async Task QueueMetadata_IncludesTransientGenresAndDurationWithoutDoubleCounting()
    {
        const string path = "C:\\temp\\queue.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata
        {
            Title = "External",
            Genres = ["Rock", "rock", ""],
            Duration = TimeSpan.FromSeconds(90)
        }));

        await _service.InitializeAsync();
        await _service.AddTransientFilesToQueueAsync([path]);
        var transientId = _service.PlayOrder.Single();
        var librarySong = _testSongs[0];
        _library.Reader.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, Song> { [librarySong.Id] = librarySong });
        _library.Reader.GetSongsDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(TimeSpan.FromSeconds(30));
        Guid[] ids = [transientId, librarySong.Id, transientId];

        var songs = await _service.GetQueueSongsAsync(ids);
        songs[transientId].Genres.Select(g => g.Name).Should().Equal("Rock");
        songs.Should().ContainKey(librarySong.Id);
        (await _service.GetQueueDurationAsync(ids)).Should().Be(TimeSpan.FromMinutes(2));
        await _library.Reader.Received().GetSongsDurationAsync(
            Arg.Is<IEnumerable<Guid>>(values => values.SequenceEqual(new[] { librarySong.Id })), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveQueueItem_WithLargeQueue_PreservesIdsAndIgnoresStaleTargets(bool shuffle)
    {
        await _service.InitializeAsync();
        var ids = new[] { _testSongs[0].Id }.Concat(Enumerable.Range(0, 50000).Select(_ => Guid.NewGuid())).ToArray();
        await _service.PlayAsync(ids);
        await _service.SetShuffleAsync(shuffle);
        var current = _testSongs[0].Id;
        var target = _service.PlayOrder.First(id => id != current);
        var last = _service.PlayOrder.Last(id => id != current);
        var expected = _service.PlayOrder.ToList();
        expected.Remove(last);
        expected.Insert(expected.IndexOf(target), last);

        _service.MoveQueueItem(last, target).Should().BeTrue();
        _service.MoveQueueItem(last, Guid.NewGuid()).Should().BeFalse();
        _service.MoveQueueItem(Guid.NewGuid(), target).Should().BeFalse();
        _service.MoveQueueItem(last, last).Should().BeFalse();

        _service.PlayOrder.Should().Equal(expected);
        _service.CurrentTrack!.Id.Should().Be(current);
        _service.UpcomingQueue[0].Should().Be(current);
    }

    [Fact]
    public async Task PlayTransientFileAsync_ReplacesTheQueueWithTheFileAndPlaysIt()
    {
        const string filePath = "C:\\temp\\transient.mp3";
        var metadata = new SongFileMetadata
        {
            Title = "Transient Song",
            Artists = new List<string> { "Temp Artist" },
            Lyrics = "Embedded lyrics",
            LrcFilePath = "C:\\temp\\transient.lrc"
        };
        _metadataService.ExtractMetadataAsync(filePath).Returns(Extracted(metadata));
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.ClearReceivedCalls();

        await _service.PlayTransientFileAsync(filePath);

        _service.CurrentTrack.Should().NotBeNull();
        _service.CurrentTrack!.Title.Should().Be("Transient Song");
        _service.PlayOrder.Should().Equal(_service.CurrentTrack.Id);
        _service.CurrentTrack!.ArtistName.Should().Be("Temp Artist");
        _service.CurrentTrack!.EmbeddedLyrics!.Text.Should().Be("Embedded lyrics");
        _service.CurrentTrack!.LrcFilePath.Should().Be("C:\\temp\\transient.lrc");
        await _audioPlayer.Received(1).LoadAsync(Arg.Is<Song>(s => s != null && s.FilePath == filePath));
        await _audioPlayer.Received(1).PlayAsync();
    }

    [Fact]
    public async Task PlayTransientFileAsync_PopulatesDenormalizedFields()
    {
        var filePath = "C:\\transient.mp3";
        var metadata = new SongFileMetadata
        {
            Title = "Transient Song",
            Artists = new List<string> { "Artist 1", "Artist 2" },
            Album = "Transient Album",
            AlbumArtists = new List<string> { "Artist 1" },
            Year = 1998,
            TrackNumber = 7,
            DiscNumber = 2,
            Duration = TimeSpan.FromMinutes(3)
        };
        _metadataService.ExtractMetadataAsync(filePath).Returns(metadata);

        await _service.PlayTransientFileAsync(filePath);

        _service.CurrentTrack.Should().NotBeNull();
        _service.CurrentTrack!.ArtistName.Should().Be("Artist 1 & Artist 2");
        _service.CurrentTrack.PrimaryArtistName.Should().Be("Artist 1");
        _service.CurrentTrack.Year.Should().Be(1998);
        _service.CurrentTrack.TrackNumber.Should().Be(7);
        _service.CurrentTrack.DiscNumber.Should().Be(2);

        _service.CurrentTrack.Album.Should().NotBeNull();
        _service.CurrentTrack.Album!.ArtistName.Should().Be("Artist 1");
        _service.CurrentTrack.Album.PrimaryArtistName.Should().Be("Artist 1");
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_AppendsAndPlaysExternalFiles()
    {
        var firstPath = "C:\\temp\\first.mp3";
        var secondPath = "C:\\temp\\second.flac";
        _metadataService.ExtractMetadataAsync(firstPath).Returns(Extracted(new SongFileMetadata { Title = "First" }));
        _metadataService.ExtractMetadataAsync(secondPath).Returns(Extracted(new SongFileMetadata { Title = "Second" }));
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.ClearReceivedCalls();
        _library.ClearReceivedCalls();

        await _service.AddTransientFilesToQueueAsync([firstPath, secondPath]);

        _service.PlayOrder.Should().HaveCount(_testSongs.Count + 2);
        var externalIds = _service.PlayOrder.TakeLast(2).ToList();
        var tracks = await _service.GetQueueSongsAsync(externalIds);
        externalIds.Select(id => tracks[id].Title).Should().ContainInOrder("First", "Second");

        await _service.SavePlaybackStateAsync();
        await _playbackStateStore.Received().SaveAsync(Arg.Is<PlaybackState>(state =>
            state.PlaybackQueueTrackIds.SequenceEqual(_testSongs.Select(song => song.Id))));

        await _service.PlayQueueItemAsync(externalIds[0]);

        await _audioPlayer.Received(1).LoadAsync(Arg.Is<Song>(song => song.FilePath == firstPath));
        await _library.Listening.DidNotReceive().StartListenSessionAsync(
            externalIds[0], Arg.Any<PlaybackContext>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddTransientFilesToQueueAsync_MatchesLibraryFilesInOneBatchAndKeepsInputOrder(bool firstAlreadyQueued)
    {
        const string external = @"C:\temp\external.mp3";
        string[] paths = [_testSongs[1].FilePath, external, _testSongs[0].FilePath];
        _library.Reader.GetSongIdsByFilePathsAsync(Arg.Is<IReadOnlyList<string>>(p => p.SequenceEqual(paths)), Arg.Any<CancellationToken>())
            .Returns(new Guid?[] { _testSongs[1].Id, null, _testSongs[0].Id });
        _metadataService.ExtractMetadataAsync(external).Returns(Extracted(new SongFileMetadata { Title = "External" }));
        await _service.InitializeAsync();
        if (firstAlreadyQueued) await _service.AddRangeToQueueAsync([_testSongs[1].Id]);
        var tracker = new EventTracker(_service);

        await _service.AddTransientFilesToQueueAsync(paths);

        tracker.QueueChangedCount.Should().Be(1);
        var ids = _service.PlayOrder;
        ids.Should().HaveCount(3);
        ids[0].Should().Be(_testSongs[1].Id);
        ids[2].Should().Be(_testSongs[0].Id);
        (await _service.GetQueueSongsAsync(ids))[ids[1]].Title.Should().Be("External");
        await _metadataService.Received(1).ExtractMetadataAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_RepeatedDropWhilePlaying_KeepsTheSavedQueue()
    {
        const string path = @"C:\temp\dropped.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata { Title = "Dropped" }));
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        await _service.AddTransientFilesToQueueAsync([path]);
        PlaybackState? saved = null;
        _playbackStateStore.SaveAsync(Arg.Do<PlaybackState>(state => saved = state)).Returns(Task.CompletedTask);
        await _service.SavePlaybackStateAsync();
        var queueId = saved!.QueueId;
        var tracker = new EventTracker(_service);

        await _service.AddTransientFilesToQueueAsync([path]);
        await _service.SavePlaybackStateAsync();

        tracker.QueueChangedCount.Should().Be(0);
        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        await _playbackStateStore.Received().SavePositionAsync(Arg.Is<PlaybackPosition>(p => p.QueueId == queueId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddTransientFilesToQueueAsync_WhenStoppedWithAQueue_PlaysTheDroppedFile(bool alreadyQueued)
    {
        const string path = "C:\\temp\\dropped.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata { Title = "Dropped" }));
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        if (alreadyQueued) await _service.AddTransientFilesToQueueAsync([path]);
        await _service.StopAsync();
        var tracker = new EventTracker(_service);

        await _service.AddTransientFilesToQueueAsync([path]);

        _service.CurrentTrack!.FilePath.Should().Be(path);
        tracker.QueueChangedCount.Should().Be(alreadyQueued ? 0 : 1);
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_WhenItsPlaybackIsSuperseded_KeepsTheQueueContext()
    {
        const string path = "C:\\temp\\dropped.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata { Title = "Dropped" }));
        var album = new PlaybackContext(PlaybackContextType.Album, Guid.NewGuid());
        await _service.PlayAsync(Ids(_testSongs), context: album);
        await _service.StopAsync();
        var opening = new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _musicServers.GetStreamUriAsync(Arg.Is<Song>(song => song.FilePath == path)).Returns(opening.Task);
        var adding = _service.AddTransientFilesToQueueAsync([path]);

        await _service.PlayQueueItemAsync(_testSongs[1].Id);
        opening.SetResult(null);
        await adding;

        _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
        await _library.Listening.Received(1).StartListenSessionAsync(_testSongs[1].Id, album);
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_WithFolder_AddsItsAudioFilesInPathOrder()
    {
        const string folder = "C:\\drop";
        _fileSystem.DirectoryExists(folder).Returns(true);
        _fileSystem.ListFolder(folder).Returns(new FolderListing(
            [("C:\\drop\\b.mp3", default), ("C:\\drop\\cover.jpg", default), ("C:\\drop\\a\\c.flac", default)], []));
        _metadataService.ExtractMetadataAsync(Arg.Any<string>())
            .Returns(call => Extracted(new SongFileMetadata { Title = Path.GetFileName(call.ArgAt<string>(0)) }));
        await _service.InitializeAsync();

        await _service.AddTransientFilesToQueueAsync([folder]);

        var tracks = await _service.GetQueueSongsAsync(_service.PlayOrder);
        _service.PlayOrder.Select(id => tracks[id].Title).Should().Equal("c.flac", "b.mp3");
    }

    private sealed class EventTracker
    {
        public EventTracker(MusicPlaybackService service)
        {
            service.ShuffleModeChanged += () => ShuffleModeChangedCount++;
            service.RepeatModeChanged += () => RepeatModeChangedCount++;
            service.QueueChanged += () => QueueChangedCount++;
        }

        public int ShuffleModeChangedCount { get; private set; }
        public int RepeatModeChangedCount { get; private set; }
        public int QueueChangedCount { get; private set; }
    }

    [Fact]
    public async Task InitializeAsync_WithDuplicateSavedQueue_RestoresUniqueTracksInOriginalOrder()
    {
        var first = _testSongs[0];
        var second = _testSongs[1];
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = [first.Id, Guid.Empty, first.Id, second.Id],
            PositionId = second.Id
        });

        await _service.InitializeAsync();

        _service.PlayOrder.Should().Equal(first.Id, second.Id);
        _service.UpcomingQueue[0].Should().Be(second.Id);
        await _service.PlayPauseAsync();
        _service.CurrentTrack.Should().BeSameAs(second);
    }

    [Fact]
    public async Task InitializeAsync_WithSongsNoLongerInTheLibrary_DropsThemAndKeepsTheShuffleOrder()
    {
        var (a, b, c) = (_testSongs[0].Id, _testSongs[1].Id, _testSongs[2].Id);
        var removed = Guid.NewGuid();
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _settingsService.Set(PlaybackSettings.IsShuffleEnabled, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = [a, removed, b, c, b, Guid.Empty],
            ShuffledQueueTrackIds = [c, removed, a, b],
            PositionId = removed,
            IsLoaded = true
        });

        await _service.InitializeAsync();

        _service.PlayOrder.Should().Equal(c, a, b);
        await _service.PlayPauseAsync();
        _service.CurrentTrack!.Id.Should().Be(c);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializeAsync_WithInvalidShuffleOfSameLength_RebuildsPermutation(bool duplicate)
    {
        var ids = _testSongs.Select(song => song.Id).ToList();
        var shuffle = ids.ToList();
        shuffle[^1] = duplicate ? ids[0] : Guid.NewGuid();
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _settingsService.Set(PlaybackSettings.IsShuffleEnabled, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = ids,
            ShuffledQueueTrackIds = shuffle,
            PositionId = ids[0],
            IsLoaded = true
        });

        await _service.InitializeAsync();

        _service.PlayOrder.Should().OnlyHaveUniqueItems();
        _service.PlayOrder.Should().BeEquivalentTo(ids);
        _service.UpcomingQueue[0].Should().Be(ids[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializeAsync_WithSavedPositionOutsideTheQueue_RemainsPlayable(bool shuffle)
    {
        var ids = _testSongs.Select(song => song.Id).ToList();
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _settingsService.Set(PlaybackSettings.IsShuffleEnabled, shuffle);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = ids,
            ShuffledQueueTrackIds = ids.AsEnumerable().Reverse().ToList(),
            PositionId = Guid.NewGuid()
        });

        await _service.InitializeAsync();
        await _service.PlayPauseAsync();

        _service.CurrentTrack.Should().NotBeNull();
        ids.Should().Contain(_service.CurrentTrack!.Id);
    }

    [Fact]
    public async Task InitializeAsync_WithCurrentTrackOutsideSavedQueue_DoesNotLoadUnqueuedTrack()
    {
        var first = _testSongs[0];
        var unqueued = _testSongs[1];
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = [first.Id],
            PositionId = unqueued.Id,
            IsLoaded = true
        });

        await _service.InitializeAsync();

        _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.DidNotReceive().LoadAsync(unqueued);
        await _service.PlayPauseAsync();
        _service.CurrentTrack.Should().BeSameAs(first);
    }

    [Fact]
    public async Task InitializeAsync_WhenCalledFirstTime_LoadsSettingsAndAppliesThem()
    {
        _audioPlayer.When(player => player.SetVolumeAsync(0.75))
            .Do(_ => _audioPlayer.VolumeChanged += Raise.Event<Action>());
        _settingsService.Set(PlaybackSettings.Volume, 0.75);
        _settingsService.Set(PlaybackSettings.IsMuted, true);
        _settingsService.Set(PlaybackSettings.IsShuffleEnabled, true);
        _settingsService.Set(PlaybackSettings.RepeatMode, RepeatMode.RepeatAll);

        await _service.InitializeAsync();

        await _audioPlayer.Received(1).SetVolumeAsync(0.75);
        await _audioPlayer.Received(1).SetMuteAsync(true);
        _service.IsShuffleEnabled.Should().BeTrue();
        _service.CurrentRepeatMode.Should().Be(RepeatMode.RepeatAll);
    }

    [Fact]
    public async Task InitializeAsync_WhenTheAudioPlayerFailsToStart_StillRestoresTheSession()
    {
        _audioPlayer.SetVolumeAsync(Arg.Any<double>()).ThrowsAsync(new InvalidOperationException("No audio output"));
        _settingsService.Set(PlaybackSettings.RepeatMode, RepeatMode.RepeatAll);
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState { PlaybackQueueTrackIds = Ids(_testSongs).ToList() });
        var tracker = new EventTracker(_service);

        await _service.InitializeAsync();

        _service.CurrentRepeatMode.Should().Be(RepeatMode.RepeatAll);
        _service.PlayOrder.Should().Equal(Ids(_testSongs));
        tracker.QueueChangedCount.Should().Be(1);
    }

    [Fact]
    public async Task InitializeAsync_WhenTheSessionCantBeRestored_StartsWithAnEmptyQueue()
    {
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState { PlaybackQueueTrackIds = Ids(_testSongs).ToList() });
        _library.Reader.GetExistingSongIdsAsync(Arg.Any<IEnumerable<Guid>>()).ThrowsAsync(new IOException("Database locked"));

        await _service.InitializeAsync();

        _service.PlayOrder.Should().BeEmpty();
        _service.CurrentTrack.Should().BeNull();
    }

    [Fact]
    public async Task RestoreSeeksTheLoadedTrackWithoutStartingPlayback()
    {
        var song = _testSongs[1];
        song.Duration = TimeSpan.FromMinutes(4);
        var elapsed = TimeSpan.FromSeconds(83);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = Ids(_testSongs).ToList(),
            PositionId = song.Id,
            IsLoaded = true,
            Elapsed = elapsed
        });

        await _service.InitializeAsync();

        Received.InOrder(() =>
        {
            _audioPlayer.LoadAsync(song);
            _audioPlayer.SeekAsync(elapsed);
        });
        await _audioPlayer.DidNotReceive().PlayAsync();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(180)]
    [InlineData(300)]
    public async Task RestoreIgnoresOffsetsOutsideTheTrack(int seconds)
    {
        var song = _testSongs[0];
        song.Duration = TimeSpan.FromMinutes(3);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = [song.Id],
            PositionId = song.Id,
            IsLoaded = true,
            Elapsed = TimeSpan.FromSeconds(seconds)
        });

        await _service.InitializeAsync();

        _service.CurrentTrack.Should().Be(song);
        await _audioPlayer.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Fact]
    public async Task InitializeAsync_WithSessionRestoreEnabled_RestoresStateSuccessfully()
    {
        var songIds = _testSongs.Select(s => s.Id).ToList();
        var savedState = new PlaybackState
        {
            PositionId = _testSongs[1].Id,
            PlaybackQueueTrackIds = songIds,
            IsLoaded = true
        };
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(savedState);
        await _service.InitializeAsync();

        _service.PlayOrder.Should().BeEquivalentTo(_testSongs.Select(s => s.Id));
        _service.CurrentTrack.Should().Be(_testSongs[1]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[1]);
        await _audioPlayer.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializeAsync_WhenTheLoadedTrackCantBeReadOrLoaded_KeepsItsPositionStopped(bool audioFails)
    {
        var songIds = _testSongs.Select(s => s.Id).ToList();
        var savedState = new PlaybackState
        {
            PlaybackQueueTrackIds = songIds,
            PositionId = _testSongs[1].Id,
            IsLoaded = true
        };
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(savedState);

        if (audioFails)
            _audioPlayer.LoadAsync(Arg.Any<Song>(), Arg.Any<Uri?>()).ThrowsAsync(new InvalidOperationException("No audio output"));
        else
            _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns((Song?)null);

        await _service.InitializeAsync();

        _service.PlayOrder.Should().BeEquivalentTo(songIds);
        _service.CurrentTrack.Should().BeNull();
        _service.UpcomingQueue[0].Should().Be(songIds[1]);
        if (!audioFails) await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
    }

    [Fact]
    public async Task PlayingNothing_LeavesPlaybackAndTheQueueAsTheyWere()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var emptyPlaylist = new SongScope.Playlist(Guid.NewGuid());
        _library.Reader.GetSongIdsAsync(emptyPlaylist, null, SongSortOrder.PlaylistOrder, Arg.Any<CancellationToken>()).Returns(new List<Guid>());

        await _service.PlayAsync(Array.Empty<Guid>());
        await _service.PlayAsync(Guid.Empty);
        (await _service.PlayScopeAsync(emptyPlaylist)).Should().BeFalse();

        await _audioPlayer.DidNotReceive().StopAsync();
        _service.PlayOrder.Should().Equal(Ids(_testSongs));
        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
    }

    [Fact]
    public async Task PlayAsync_WithInvalidStartIndex_PlaysFromBeginning()
    {
        await _service.InitializeAsync();

        await _service.PlayAsync(Ids(_testSongs), 99);

        _service.CurrentTrack.Should().Be(_testSongs[0]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[0]);
    }

    [Fact]
    public async Task PlayPauseAsync_WhenStoppedWithQueue_PlaysFromCurrentIndex()
    {
        await _service.InitializeAsync();

        await _service.PlayAsync(Ids(_testSongs), 2);
        await _service.StopAsync();
        _audioPlayer.IsPlaying.Returns(false);
        _audioPlayer.ClearReceivedCalls();

        await _service.PlayPauseAsync();

        _service.CurrentTrack.Should().Be(_testSongs[2]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[2]);
    }

    [Fact]
    public async Task RepeatOne_ReplaysTheTrackWhenItEndsButNextStillMovesOn()
    {
        await _service.InitializeAsync();
        await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);
        await _service.PlayAsync(Ids(_testSongs), _testSongs.Count - 2);

        await _service.NextAsync();
        _service.CurrentTrack.Should().Be(_testSongs[^1]);
        await _service.NextAsync();
        _service.CurrentTrack.Should().Be(_testSongs[0]);

        _audioPlayer.ClearReceivedCalls();
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().Be(_testSongs[0]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[0]);
    }

    [Fact]
    public async Task TrackChanged_IsRaisedOncePerTrackWithItsListenAlreadyStarted()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, Arg.Any<PlaybackContext>()).Returns(42L);
        await _service.InitializeAsync();
        var seen = new List<(Guid? Track, long? Listen)>();
        _service.TrackChanged += () => seen.Add((_service.CurrentTrack?.Id, _service.CurrentListenHistoryId));

        await _service.PlayAsync(Ids(_testSongs), 1);
        _audioPlayer.MediaOpened += Raise.Event<Action>();

        seen.Should().Equal((_testSongs[1].Id, 42L));
    }

    [Fact]
    public async Task DisposeAsync_AfterDispose_StillEndsTheListen()
    {
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(7L);
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);

        _service.Dispose();
        await _service.DisposeAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(7L, Arg.Any<TimeSpan>(), PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task StopAfterTrack_StopsWhenTheTrackEndsButNextStillMovesOn()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _service.ScheduleStop(PlaybackStopMode.AfterTrack);

        await _service.NextAsync();
        _service.CurrentTrack.Should().Be(_testSongs[1]);
        _service.StopMode.Should().Be(PlaybackStopMode.AfterTrack);

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().BeNull();
        _service.StopMode.Should().Be(PlaybackStopMode.Off);
    }

    [Fact]
    public async Task NextAsync_AtEndOfQueueWithNoRepeat_StopsPlayback()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), _testSongs.Count - 1);

        await _service.NextAsync();

        _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.Received(1).StopAsync();
    }

    [Fact]
    public async Task PreviousAsync_WithRepeatOne_RestartsAPlayingTrackAndOtherwiseGoesBack()
    {
        await _service.InitializeAsync();
        await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);
        await _service.PlayAsync(Ids(_testSongs), 1);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(10));
        _audioPlayer.ClearReceivedCalls();

        await _service.PreviousAsync();

        _service.CurrentTrack.Should().Be(_testSongs[1]);
        await _audioPlayer.Received(1).SeekAsync(TimeSpan.Zero);
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(1));
        await _service.PreviousAsync();
        _service.CurrentTrack.Should().Be(_testSongs[0]);
    }

    [Fact]
    public async Task PreviousAsync_AtStartOfQueueWithRepeatAll_PlaysLastSong()
    {
        await _service.InitializeAsync();
        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(1));

        await _service.PreviousAsync();

        _service.CurrentTrack.Should().Be(_testSongs.Last());
        await _audioPlayer.Received(1).LoadAsync(_testSongs.Last());
    }

    [Theory]
    [InlineData(true, 0, RepeatMode.Off, 2)]
    [InlineData(false, 2, RepeatMode.Off, 0)]
    [InlineData(false, 1, RepeatMode.Off, null)]
    [InlineData(false, 1, RepeatMode.RepeatAll, 2)]
    public async Task Navigation_SkipsDeletedSongsInTheRequestedDirection(bool forward, int start, RepeatMode repeat, int? expected)
    {
        await _service.InitializeAsync();
        await _service.SetRepeatModeAsync(repeat);
        await _service.PlayAsync(Ids(_testSongs.Take(3)), start);
        var deleted = _testSongs[forward ? start + 1 : start - 1];
        _library.Reader.GetSongByIdAsync(deleted.Id).Returns((Song?)null);

        await (forward ? _service.NextAsync() : _service.PreviousAsync());

        (_service.CurrentTrack?.Id).Should().Be(expected is { } index ? _testSongs[index].Id : null);
    }

    [Fact]
    public async Task PlayAsync_CreatesListenSessionAndSetsContext()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(100L);

        await _service.PlayAsync(_testSongs[0].Id);

        _service.CurrentListenHistoryId.Should().Be(100L);
        await _library.Listening.Received(1).StartListenSessionAsync(
            _testSongs[0].Id,
            Arg.Is<PlaybackContext>(c => c != null && c.Type == PlaybackContextType.Library && c.ContextId == null));
    }

    [Fact]
    public async Task Stop_ReportsNoPositionOrDurationWhileThePlayerStillHoldsTheSong()
    {
        await _service.PlayAsync(Ids(_testSongs), 0);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(5));
        _audioPlayer.Duration.Returns(TimeSpan.FromSeconds(30));
        (TimeSpan Position, TimeSpan Duration)? seenOnTrackChange = null;
        _service.TrackChanged += () => seenOnTrackChange = (_service.CurrentPosition, _service.Duration);

        await _service.StopAsync();

        seenOnTrackChange.Should().Be((TimeSpan.Zero, TimeSpan.Zero));
    }

    [Fact]
    public async Task StopAsync_WithActiveSession_FinalizesSessionAsPausedAndAbandoned()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(200L);
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(30));

        await _service.StopAsync();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentListenHistoryId.Should().BeNull();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            200L,
            TimeSpan.FromSeconds(30),
            PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task NextAsync_WithActiveSession_FinalizesSessionAsSkipped()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(300L);
        await _service.PlayAsync(Ids(_testSongs), 0);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(45));

        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(301L);

        await _service.NextAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            300L,
            TimeSpan.FromSeconds(45),
            PlaybackEndReason.Skipped);

        _service.CurrentListenHistoryId.Should().Be(301L);
        _service.CurrentTrack.Should().Be(_testSongs[1]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[1]);
    }

    [Fact]
    public async Task OnPlaybackEnded_FinalizesSessionAsFinishedAndAdvancesQueue()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(400L);
        await _service.PlayAsync(Ids(_testSongs), 0);

        var duration = TimeSpan.FromMinutes(3);
        _audioPlayer.Duration.Returns(duration);

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            400L,
            duration,
            PlaybackEndReason.Finished);

        _service.CurrentTrack.Should().Be(_testSongs[1]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[1]);
    }

    [Theory]
    [InlineData(PlaybackContextType.Album)]
    [InlineData(PlaybackContextType.Artist)]
    [InlineData(PlaybackContextType.Folder)]
    [InlineData(PlaybackContextType.Genre)]
    [InlineData(PlaybackContextType.Playlist)]
    [InlineData(PlaybackContextType.SmartPlaylist)]
    public async Task PlayingACollection_StartsTheListenSessionWithThatCollectionAsContext(PlaybackContextType type)
    {
        await _service.InitializeAsync();
        var id = Guid.NewGuid();
        var songIds = _testSongs.Select(s => s.Id).ToList();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(500L);

        switch (type)
        {
            case PlaybackContextType.Album:
                _library.Reader.GetSongIdsAsync(new SongScope.Album(id), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>()).Returns(songIds);
                await _service.PlayScopeAsync(new SongScope.Album(id));
                break;
            case PlaybackContextType.Artist:
                _library.Reader.GetSongIdsAsync(new SongScope.Artist(id), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>()).Returns(songIds);
                await _service.PlayScopeAsync(new SongScope.Artist(id));
                break;
            case PlaybackContextType.Folder:
                _library.Reader.GetSongIdsAsync(new SongScope.Folder(id), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>()).Returns(songIds);
                await _service.PlayScopeAsync(new SongScope.Folder(id));
                break;
            case PlaybackContextType.Genre:
                _library.Reader.GetSongIdsAsync(new SongScope.Genre(id), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>()).Returns(songIds);
                await _service.PlayScopeAsync(new SongScope.Genre(id));
                break;
            case PlaybackContextType.SmartPlaylist:
                _smartPlaylists.GetMatchingSongIdsAsync(id, token: Arg.Any<CancellationToken>()).Returns(songIds);
                (await _service.PlaySmartPlaylistAsync(id)).Should().BeTrue();
                break;
            default:
                _library.Reader.GetSongIdsAsync(new SongScope.Playlist(id), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>()).Returns(songIds);
                await _service.PlayScopeAsync(new SongScope.Playlist(id));
                break;
        }

        await _library.Listening.Received(1).StartListenSessionAsync(
            _testSongs[0].Id, Arg.Is<PlaybackContext>(c => c != null && c.Type == type && c.ContextId == id));
        _service.CurrentListenHistoryId.Should().Be(500L);
    }

    [Fact]
    public async Task DisposeAsync_FinalizesActiveSessionAsPausedAndAbandoned()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(600L);
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(15));

        await _service.DisposeAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            600L,
            TimeSpan.FromSeconds(15),
            PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task PlayTransientFileAsync_StartsTransientSessionAndFinalizesPrevious()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(100L);

        await _service.PlayAsync(_testSongs[0].Id);

        var filePath = "C:\\temp\\transient.mp3";
        var metadata = new SongFileMetadata { Title = "Transient Song", Artists = new List<string> { "Temp Artist" } };
        _metadataService.ExtractMetadataAsync(filePath).Returns(Extracted(metadata));

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(20));
        _audioPlayer.ClearReceivedCalls();
        _library.ClearReceivedCalls();

        await _service.PlayTransientFileAsync(filePath);
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            100L,
            TimeSpan.FromSeconds(20),
            PlaybackEndReason.Skipped);

        _service.CurrentListenHistoryId.Should().BeNull();
        await _library.Listening.DidNotReceiveWithAnyArgs().StartListenSessionAsync(Guid.Empty, default!);
    }

    [Fact]
    public async Task PlayTransientFileAsync_WhenFileIsInTheLibrary_PlaysAndRecordsTheLibrarySong()
    {
        await _service.InitializeAsync();

        const string filePath = "C:\\temp\\transient-in-library.mp3";
        var metadata = new SongFileMetadata
        {
            Title = "Transient Song",
            Artists = new List<string> { "Temp Artist" }
        };
        _metadataService.ExtractMetadataAsync(filePath).Returns(Extracted(metadata));

        var mappedSong = new Song
        {
            Id = Guid.NewGuid(),
            Title = "Library Version",
            FilePath = filePath,
            Folder = new Folder { Path = "C:\\temp" }
        };

        _library.Reader.GetSongIdsByFilePathsAsync(Arg.Is<IReadOnlyList<string>>(paths => paths.Single() == filePath),
            Arg.Any<CancellationToken>()).Returns(new Guid?[] { mappedSong.Id });
        _library.Reader.GetSongByIdAsync(mappedSong.Id).Returns(mappedSong);
        _library.Listening.StartListenSessionAsync(mappedSong.Id, Arg.Any<PlaybackContext>()).Returns(777L);

        await _service.PlayTransientFileAsync(filePath);

        _service.CurrentTrack.Should().BeSameAs(mappedSong);
        _service.CurrentListenHistoryId.Should().Be(777L);
        await _library.Listening.Received(1).StartListenSessionAsync(
            mappedSong.Id,
            Arg.Is<PlaybackContext>(c => c != null && c.Type == PlaybackContextType.Transient && c.ContextId == null));
    }

    [Fact]
    public async Task PlayQueueItemAsync_WhenSkippingDeletedSongs_FinalizesPreviousSessionCorrectly()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(700L);
        await _service.PlayAsync(_testSongs[0].Id);

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(15));

        await _service.AddRangeToQueueAsync([_testSongs[1].Id, _testSongs[2].Id]);

        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns((Song?)null);

        _library.Reader.GetSongByIdAsync(_testSongs[2].Id).Returns(_testSongs[2]);
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(701L);

        await _service.PlayQueueItemAsync(_testSongs[1].Id);
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            700L,
            TimeSpan.FromSeconds(15),
            PlaybackEndReason.Skipped);

        _service.CurrentTrack.Should().Be(_testSongs[2]);
        _service.CurrentListenHistoryId.Should().Be(701L);
    }

    [Fact]
    public async Task PreviousAsync_Under3Seconds_FinalizesSessionAsSkipped()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(900L);
        await _service.PlayAsync(Ids(_testSongs), 1);

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(2));

        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(901L);

        await _service.PreviousAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            900L,
            TimeSpan.FromSeconds(2),
            PlaybackEndReason.Skipped);

        _service.CurrentListenHistoryId.Should().Be(901L);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[0]);
        _service.CurrentTrack.Should().Be(_testSongs[0]);
    }

    [Fact]
    public async Task PreviousAsync_Over3Seconds_DoesNotFinalizeSession()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(1000L);
        await _service.PlayAsync(Ids(_testSongs), 1);

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(10));
        _library.ClearReceivedCalls();

        await _service.PreviousAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.DidNotReceiveWithAnyArgs().FinalizeListenSessionAsync(default, default, default);
        await _library.Listening.DidNotReceive().StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>());

        _service.CurrentListenHistoryId.Should().Be(1000L);
        _service.CurrentTrack.Should().Be(_testSongs[1]);

        await _audioPlayer.Received(1).SeekAsync(TimeSpan.Zero);
    }

    [Fact]
    public async Task SetShuffleAsync_KeepsTheCurrentSongFirstAndEveryOtherSongReachable()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), startIndex: 2);
        var eventTracker = new EventTracker(_service);

        await _service.SetShuffleAsync(true);

        _service.IsShuffleEnabled.Should().BeTrue();
        _service.CurrentTrack.Should().Be(_testSongs[2]);
        _service.PlayOrder[0].Should().Be(_testSongs[2].Id);
        _service.UpcomingQueue.Should().BeEquivalentTo(Ids(_testSongs));
        _settingsService.Get(PlaybackSettings.IsShuffleEnabled).Should().BeTrue();
        eventTracker.ShuffleModeChangedCount.Should().Be(1);
        eventTracker.QueueChangedCount.Should().Be(1);

        await _service.SetShuffleAsync(false);
        _service.PlayOrder.Should().Equal(Ids(_testSongs));
        _service.UpcomingQueue.Should().Equal(Ids(_testSongs.Skip(2)));
    }

    [Fact]
    public async Task PlayNextAsync_WithEmptyQueue_AddsSongAtBeginning()
    {
        await _service.InitializeAsync();
        var songToAdd = _testSongs[0];

        await _service.PlayNextAsync([songToAdd.Id]);

        _service.PlayOrder.Should().HaveCount(1);
        _service.PlayOrder[0].Should().Be(songToAdd.Id);
    }

    [Fact]
    public async Task RemoveFromQueueAsync_WhenRemovingCurrentTrack_GoesStraightToTheNextOne()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(2101L);
        await _service.PlayAsync(Ids(_testSongs), 1);

        var position = TimeSpan.FromSeconds(91);
        _audioPlayer.CurrentPosition.Returns(_ => position);
        _audioPlayer.LoadAsync(_testSongs[2]).Returns(_ =>
        {
            position = TimeSpan.Zero;
            return Task.CompletedTask;
        });
        _library.Listening.StartListenSessionAsync(Arg.Any<Guid>(), Arg.Any<PlaybackContext>()).Returns(2102L);
        var tracks = new List<Song?>();
        _service.TrackChanged += () => tracks.Add(_service.CurrentTrack);

        await _service.RemoveFromQueueAsync(_testSongs[1].Id);
        await _service.AwaitPendingOperationsAsync();

        tracks.Should().Equal(_testSongs[2]);
        await _audioPlayer.DidNotReceive().StopAsync();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            2101L,
            TimeSpan.FromSeconds(91),
            PlaybackEndReason.Skipped);
        _service.CurrentListenHistoryId.Should().Be(2102L);
    }

    [Fact]
    public async Task NextAsync_WhileTheSongAfterARemovedPlayingSongIsOpening_PlaysThatSong()
    {
        await _service.PlayAsync(Ids(_testSongs));
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(lookup.Task, Task.FromResult<Song?>(_testSongs[1]));
        var removing = _service.RemoveFromQueueAsync(_testSongs[0].Id);

        _service.NextTrackId.Should().Be(_testSongs[1].Id);
        await _service.NextAsync();
        lookup.SetResult(_testSongs[1]);
        await removing;

        _service.CurrentTrack.Should().Be(_testSongs[1]);
    }

    [Fact]
    public async Task PlaybackEnded_WithRepeatOneAfterThePlayingSongWasRemoved_PlaysTheNextSong()
    {
        await _service.PlayAsync(Ids(_testSongs));
        await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(lookup.Task, Task.FromResult<Song?>(_testSongs[1]));
        var removing = _service.RemoveFromQueueAsync(_testSongs[0].Id);
        await _service.PlayAsync(Array.Empty<Guid>());
        lookup.SetResult(_testSongs[1]);
        await removing;

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().Be(_testSongs[1]);
    }

    [Fact]
    public async Task PlaybackEnded_WhenARequestThatPlaysNothingArrivesWhileTheListenIsSaved_StillMovesOn()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.FinalizeListenSessionAsync(101L, Arg.Any<TimeSpan>(), PlaybackEndReason.Finished).Returns(saving.Task);

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.PlayAsync(Array.Empty<Guid>());
        saving.SetResult();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
    }

    [Fact]
    public async Task RemoveFromQueueAsync_WhenCurrentTrackIsRemoved_KeepsTheSleepTimer()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), 1);
        _service.ScheduleStop(PlaybackStopMode.Timer, TimeSpan.FromMinutes(30));

        await _service.RemoveFromQueueAsync(_testSongs[1].Id);

        _service.CurrentTrack.Should().Be(_testSongs[2]);
        _service.StopMode.Should().Be(PlaybackStopMode.Timer);
    }

    [Fact]
    public async Task RemoveFromQueueAsync_WhenLastCurrentTrackIsRemovedWithoutRepeat_Stops()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), _testSongs.Count - 1);

        await _service.RemoveFromQueueAsync(_testSongs[^1].Id);

        _service.CurrentTrack.Should().BeNull();
        _service.PlayOrder.Should().NotBeEmpty();
        await _audioPlayer.Received(1).StopAsync();
    }

    [Fact]
    public async Task RemoveFromQueueAsync_WhenLastCurrentTrackIsRemovedWithRepeatAll_WrapsToFirstSurvivor()
    {
        await _service.InitializeAsync();
        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);
        await _service.PlayAsync(Ids(_testSongs), _testSongs.Count - 1);

        await _service.RemoveFromQueueAsync(_testSongs[^1].Id);

        _service.CurrentTrack.Should().Be(_testSongs[0]);
    }

    [Fact]
    public async Task RemoveFromQueueAsync_WhenRemovingTrackBeforeCurrent_AdjustsCurrentIndex()
    {
        await _service.InitializeAsync();

        await _service.PlayAsync(Ids(_testSongs), 2);
        var songToRemove = _testSongs[0];

        await _service.RemoveFromQueueAsync(songToRemove.Id);

        _service.PlayOrder.Should().NotContain(songToRemove.Id);
        _service.CurrentTrack.Should().Be(_testSongs[2]);
        _service.UpcomingQueue[0].Should().Be(_testSongs[2].Id);
        await _audioPlayer.DidNotReceive().StopAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearQueueAsync_WithLargeQueue_ClearsPlaybackAndSavedState(bool shuffled)
    {
        await _service.InitializeAsync();
        var ids = new[] { _testSongs[0].Id }.Concat(Enumerable.Range(0, 50000).Select(_ => Guid.NewGuid())).ToList();
        await _service.PlayAsync(ids);
        await _service.SetShuffleAsync(shuffled);
        PlaybackState? savedState = null;
        _playbackStateStore.SaveAsync(Arg.Do<PlaybackState>(state => savedState = state))
            .Returns(Task.CompletedTask);

        await _service.ClearQueueAsync();
        await _service.SavePlaybackStateAsync();

        _service.PlayOrder.Should().BeEmpty();
        _service.UpcomingQueue.Should().BeEmpty();
        _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.Received(1).StopAsync();
        savedState.Should().NotBeNull();
        savedState!.PlaybackQueueTrackIds.Should().BeEmpty();
        savedState.ShuffledQueueTrackIds.Should().BeEmpty();
        savedState.PositionId.Should().BeNull();

        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(savedState);
        using var restored = new MusicPlaybackService(_settingsService, _playbackStateStore, _audioPlayer, _mediaControls, _library.Reader, _smartPlaylists, _library.Listening, _metadataService, _fileSystem, _musicServers, _logger);
        await restored.InitializeAsync();
        restored.PlayOrder.Should().BeEmpty();
        restored.CurrentTrack.Should().BeNull();
    }

    [Fact]
    public async Task ClearQueueAsync_WithExternalFile_DiscardsMetadataBeforeAddingItAgain()
    {
        const string path = "C:\\temp\\queue.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata { Title = "Before edit" }));
        _library.Reader.GetExistingSongIdsAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new HashSet<Guid>());
        await _service.InitializeAsync();
        await _service.AddTransientFilesToQueueAsync([path]);
        var previousId = _service.CurrentTrack!.Id;

        await _service.ClearQueueAsync();
        (await _service.GetQueueSongsAsync([previousId])).Should().BeEmpty();
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata { Title = "After edit" }));
        await _service.AddTransientFilesToQueueAsync([path]);

        _service.PlayOrder.Should().ContainSingle();
        _service.CurrentTrack!.Title.Should().Be("After edit");
        _service.CurrentTrack.Id.Should().NotBe(previousId);
        await _metadataService.Received(2).ExtractMetadataAsync(path);
    }

    [Fact]
    public async Task SetRepeatModeAsync_WhenChanged_UpdatesPropertyAndSaves()
    {
        await _service.InitializeAsync();
        var eventTracker = new EventTracker(_service);

        await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);

        _service.CurrentRepeatMode.Should().Be(RepeatMode.RepeatOne);
        _settingsService.Get(PlaybackSettings.RepeatMode).Should().Be(RepeatMode.RepeatOne);
        eventTracker.RepeatModeChangedCount.Should().Be(1);
    }

    [Fact]
    public async Task PlaybackAndPauseSaveTheLatestPositionWithoutClosingOrRewritingTheQueue()
    {
        _testSongs[1].Duration = TimeSpan.FromMinutes(4);
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        await _service.NextAsync();
        await _service.SavePlaybackStateAsync();
        _audioPlayer.IsPlaying.Returns(true);
        _clock.Advance(TimeSpan.FromSeconds(20));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(20));
        _audioPlayer.PositionChanged += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        await _playbackStateStore.Received().SavePositionAsync(Arg.Is<PlaybackPosition>(p =>
            p.PositionId == _testSongs[1].Id && p.IsLoaded && p.Elapsed == TimeSpan.FromSeconds(20)));

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(23));
        _audioPlayer.PositionChanged += Raise.Event<Action>();
        await _playbackStateStore.DidNotReceive().SavePositionAsync(Arg.Is<PlaybackPosition>(p =>
            p.Elapsed == TimeSpan.FromSeconds(23)));
        await _service.PlayPauseAsync();
        await _service.AwaitPendingOperationsAsync();
        await _playbackStateStore.Received().SavePositionAsync(Arg.Is<PlaybackPosition>(p =>
            p.PositionId == _testSongs[1].Id && p.Elapsed == TimeSpan.FromSeconds(23)));
        await _playbackStateStore.Received(1).SaveAsync(Arg.Any<PlaybackState>());
    }

    [Fact]
    public async Task SavingDuringALoadDoesNotCarryThePreviousSongsTimeIntoTheNextSong()
    {
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _testSongs[1].Duration = TimeSpan.FromMinutes(4);
        _audioPlayer.LoadAsync(_testSongs[1]).Returns(loading.Task);
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(80));

        var next = _service.NextAsync();
        await _service.SavePlaybackStateAsync();
        loading.SetResult();
        await next;

        await _playbackStateStore.Received().SaveAsync(Arg.Is<PlaybackState>(state =>
            state.PositionId == _testSongs[1].Id && state.Elapsed == TimeSpan.Zero));
    }

    [Fact]
    public async Task PlayDuringLoad_SavesProgressAfterTheTrackStarts()
    {
        var song = _testSongs[0];
        song.Duration = TimeSpan.FromMinutes(4);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.LoadAsync(song).Returns(loaded.Task);
        _audioPlayer.PlayAsync().Returns(async _ => { await loaded.Task; return (TimeSpan?)TimeSpan.Zero; });
        await _service.InitializeAsync();

        var loading = _service.PlayAsync(song.Id);
        var resume = _service.PlayPauseAsync();
        loaded.SetResult();
        await Task.WhenAll(loading, resume);
        await _service.SavePlaybackStateAsync();
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(83));
        await _service.SavePlaybackStateAsync();

        await _audioPlayer.Received(1).PlayAsync();
        await _playbackStateStore.Received().SavePositionAsync(Arg.Is<PlaybackPosition>(p =>
            p.PositionId == song.Id && p.IsLoaded && p.Elapsed == TimeSpan.FromSeconds(83)));
    }

    [Fact]
    public async Task ReplayingTheSameSong_AnOlderLoadCannotExposeItsPositionDuringReload()
    {
        var song = _testSongs[0];
        song.Duration = TimeSpan.FromMinutes(4);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.LoadAsync(song).Returns(first.Task, second.Task);
        await _service.InitializeAsync();

        var loading = _service.PlayAsync(song.Id);
        var replay = _service.PlayQueueItemAsync(song.Id);
        first.SetResult();
        await loading;
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(85));
        await _service.SavePlaybackStateAsync();
        second.SetResult();
        await replay;

        await _playbackStateStore.Received().SaveAsync(Arg.Is<PlaybackState>(s =>
            s.PositionId == song.Id && s.IsLoaded && s.Elapsed == TimeSpan.Zero));
    }

    [Fact]
    public async Task RapidTrackChangesSaveTheMostRecentSelectionWithoutWaitingForShutdown()
    {
        var saved = new TaskCompletionSource<PlaybackState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _playbackStateStore.SaveAsync(Arg.Any<PlaybackState>()).Returns(call =>
        {
            saved.TrySetResult(call.Arg<PlaybackState>());
            return Task.CompletedTask;
        });
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        await _service.NextAsync();
        await _service.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(2));

        var state = await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        state.PositionId.Should().Be(_testSongs[2].Id);
        state.IsLoaded.Should().BeTrue();
    }

    [Fact]
    public async Task PausingWhileTheQueueIsSavingPersistsTheMostRecentTrackAfterTheWrite()
    {
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _playbackStateStore.SaveAsync(Arg.Any<PlaybackState>()).Returns(writing.Task);
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var saving = _service.SavePlaybackStateAsync();
        await _service.NextAsync();
        _audioPlayer.IsPlaying.Returns(true);
        await _service.PlayPauseAsync();
        writing.SetResult();
        await saving;
        await _service.AwaitPendingOperationsAsync();
        await _playbackStateStore.Received().SavePositionAsync(Arg.Is<PlaybackPosition>(p =>
            p.PositionId == _testSongs[1].Id && p.IsLoaded));
    }

    [Fact]
    public async Task SavePlaybackStateAsync_WhenCalled_SavesCorrectState()
    {
        await _service.InitializeAsync();

        await _service.PlayAsync(Ids(_testSongs), 2);

        _testSongs[2].Duration = TimeSpan.FromMinutes(4);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(83));
        await _service.SavePlaybackStateAsync();

        await _playbackStateStore.Received(1).SaveAsync(Arg.Is<PlaybackState>(state =>
            state != null &&
            state.PositionId == _testSongs[2].Id && state.IsLoaded && state.Elapsed == TimeSpan.FromSeconds(83) &&
            state.PlaybackQueueTrackIds.SequenceEqual(_testSongs.Select(s => s.Id))
        ));
    }

    [Fact]
    public async Task OnAudioPlayerErrorOccurred_ShouldStopPlayback()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);

        _audioPlayer.ErrorOccurred += Raise.Event<Action>();

        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.Received(1).StopAsync();
    }

    [Fact]
    public async Task MediaControls_WhileOpening_IgnoreDuplicatePlayAndHonorPause()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.IsOpening.Returns(true);
        _audioPlayer.IsPlaying.Returns(false);
        _audioPlayer.ClearReceivedCalls();

        _mediaControls.PlayPressed += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        await _audioPlayer.DidNotReceive().PauseAsync();
        _mediaControls.PausePressed += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.DidNotReceive().PlayAsync();
        await _audioPlayer.Received(1).PauseAsync();
    }

    [Fact]
    public async Task MediaControlsPlayPressed_AfterStop_PlaysTheQueue()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        await _service.StopAsync();

        _mediaControls.PlayPressed += Raise.Event<Action>();

        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().Be(_testSongs[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MediaControlsPlayAndPause_DoNotToggleWhenAlreadyInThatState(bool isPlaying)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.IsPlaying.Returns(isPlaying);
        _audioPlayer.ClearReceivedCalls();

        if (isPlaying) _mediaControls.PlayPressed += Raise.Event<Action>();
        else _mediaControls.PausePressed += Raise.Event<Action>();

        await _service.AwaitPendingOperationsAsync();
        await _audioPlayer.DidNotReceive().PlayAsync();
        await _audioPlayer.DidNotReceive().PauseAsync();
    }

    [Fact]
    public async Task MediaControlsNextAndPrevious_MoveThroughTheQueue()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(1));

        _mediaControls.NextPressed += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().Be(_testSongs[1]);

        _mediaControls.PreviousPressed += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().Be(_testSongs[0]);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, false)]
    public async Task MediaControlsNavigation_FollowsThePositionInTheQueue(int startIndex, bool canGoNext)
    {
        await _service.InitializeAsync();
        _mediaControls.ClearReceivedCalls();

        await _service.PlayAsync(Ids(_testSongs), startIndex);
        _audioPlayer.MediaOpened += Raise.Event<Action>();

        _mediaControls.ReceivedCalls().Last(call => call.GetMethodInfo().Name == nameof(ISystemMediaControls.SetNavigationEnabled))
            .GetArguments().Should().Equal(canGoNext, true);
    }

    [Fact]
    public async Task Duration_UsesOneConsistentPlayerReading()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(4), TimeSpan.Zero);

        _service.Duration.Should().Be(TimeSpan.FromMinutes(4));
    }

    [Fact]
    public async Task SeekAsync_ReportsTheRequestedPositionWithTheTaggedDurationBeforeThePlayerKnowsTheLength()
    {
        _testSongs[0].Duration = TimeSpan.FromMinutes(3);
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(5));

        await _service.SeekAsync(TimeSpan.FromSeconds(90));

        _mediaControls.Received().SetTimeline(TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task SeekAsync_WhilePaused_RefreshesThePositionWithoutCountingPlayback()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(1L);
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.IsPlaying.Returns(false);
        var target = TimeSpan.FromSeconds(120);
        _audioPlayer.CurrentPosition.Returns(target);
        var reports = new List<TimeSpan>();
        _service.PositionChanged += () => reports.Add(_service.CurrentPosition);

        await _service.SeekAsync(target);
        await _service.AwaitPendingOperationsAsync();

        reports.Should().Equal(target);
        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>());
    }

    [Fact]
    public async Task SeekAsync_FinishingAfterATrackChange_DoesNotReportItsPosition()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var seek = new TaskCompletionSource();
        _audioPlayer.SeekAsync(Arg.Any<TimeSpan>()).Returns(seek.Task);

        var seekTask = _service.SeekAsync(TimeSpan.FromSeconds(90));
        await _service.NextAsync();
        var positionChanges = 0;
        _service.PositionChanged += () => positionChanges++;
        seek.SetResult();
        await seekTask;

        positionChanges.Should().Be(0);
        _mediaControls.DidNotReceive().SetTimeline(TimeSpan.FromSeconds(90), Arg.Any<TimeSpan>());
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(-1, false)]
    [InlineData(181, false)]
    public async Task MediaControlsSeekRequested_SeeksOnlyWithinTheTrack(int seconds, bool seeks)
    {
        _testSongs[0].Duration = TimeSpan.FromMinutes(3);
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);
        var position = TimeSpan.FromSeconds(seconds);

        _mediaControls.SeekRequested += Raise.Event<Action<TimeSpan>>(position);
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.Received(seeks ? 1 : 0).SeekAsync(position);
    }

    [Fact]
    public async Task MediaControls_FollowThePlayerAndStayClearedAfterStop()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.MediaOpened += Raise.Event<Action>();
        _audioPlayer.IsPlaying.Returns(true);
        _audioPlayer.StateChanged += Raise.Event<Action>();
        await _mediaControls.Received(1).SetNowPlayingAsync(_testSongs[0]);
        _mediaControls.Received(1).SetPlaybackStatus(SystemMediaPlaybackStatus.Playing);

        await _service.StopAsync();
        _mediaControls.Received(1).Clear();
        _mediaControls.ClearReceivedCalls();
        _audioPlayer.StateChanged += Raise.Event<Action>();

        _mediaControls.DidNotReceive().SetPlaybackStatus(Arg.Any<SystemMediaPlaybackStatus>());
        _mediaControls.DidNotReceive().SetTimeline(Arg.Any<TimeSpan>(), Arg.Any<TimeSpan>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlayNextAsync_PreservesRequestedOrderAfterMovingEarlierTracks(bool shuffled)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), 2);
        await _service.SetShuffleAsync(shuffled);

        await _service.PlayNextAsync([_testSongs[0].Id]);
        await _service.PlayNextAsync([_testSongs[1].Id]);

        _service.UpcomingQueue.Take(3).Should().Equal(_testSongs[2].Id, _testSongs[1].Id, _testSongs[0].Id);
        await _service.NextAsync();
        _service.CurrentTrack.Should().Be(_testSongs[1]);
        await _service.NextAsync();
        _service.CurrentTrack.Should().Be(_testSongs[0]);
    }

    [Theory]
    [InlineData("lookup", false)]
    [InlineData("lookup", true)]
    [InlineData("session", false)]
    [InlineData("session", true)]
    [InlineData("load", false)]
    [InlineData("load", true)]
    public async Task PlayAsync_WhenSuperseded_DoesNotResumeOrReplaceNewerState(string delayAt, bool stop)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = _testSongs[0];
        var second = _testSongs[1];
        _library.Listening.StartListenSessionAsync(first.Id, Arg.Any<PlaybackContext>()).Returns(101L);
        _library.Listening.StartListenSessionAsync(second.Id, Arg.Any<PlaybackContext>()).Returns(202L);
        if (delayAt == "lookup")
            _library.Reader.GetSongByIdAsync(first.Id).Returns(async _ => { await release.Task; return (Song?)first; });
        else if (delayAt == "session")
            _library.Listening.StartListenSessionAsync(first.Id, Arg.Any<PlaybackContext>())
                .Returns(async _ => { await release.Task; return (long?)101L; });
        else
            _audioPlayer.LoadAsync(first).Returns(release.Task);

        var oldRequest = _service.PlayAsync(first.Id);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(120));
        if (stop) await _service.StopAsync();
        else await _service.PlayAsync(second.Id);
        release.SetResult();
        await oldRequest.WaitAsync(TimeSpan.FromSeconds(2));
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().Be(stop ? null : second);
        _service.CurrentListenHistoryId.Should().Be(stop ? null : 202L);
        await _audioPlayer.Received(stop ? 0 : 1).PlayAsync();
        if (delayAt != "lookup")
        {
            var reason = delayAt == "load" && !stop ? PlaybackEndReason.Skipped : PlaybackEndReason.PausedAndAbandoned;
            await _library.Listening.Received(1).FinalizeListenSessionAsync(101L, TimeSpan.Zero, reason);
        }
    }

    [Fact]
    public async Task PlayAlbumAsync_WhenLookupFinishesAfterNewSelection_KeepsNewQueue()
    {
        var release = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var albumId = Guid.NewGuid();
        _library.Reader.GetSongIdsAsync(new SongScope.Album(albumId), null, SongSortOrder.TrackNumberAsc, Arg.Any<CancellationToken>()).Returns(release.Task);
        var oldRequest = _service.PlayScopeAsync(new SongScope.Album(albumId));

        await _service.PlayAsync(_testSongs[1].Id);
        release.SetResult([_testSongs[0].Id]);
        await oldRequest;

        _service.CurrentTrack.Should().Be(_testSongs[1]);
        _service.PlayOrder.Should().Equal(_testSongs[1].Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrackChange_SupersededByARequestThatPlaysNothing_LeavesPlaybackAsItWas(bool newQueue)
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(lookup.Task);
        var emptyPlaylist = Guid.NewGuid();
        _smartPlaylists.GetMatchingSongIdsAsync(emptyPlaylist, token: Arg.Any<CancellationToken>()).Returns(new List<Guid>());
        var change = newQueue ? _service.PlayAsync(Ids(_testSongs.Skip(1).Take(2))) : _service.NextAsync();

        (await _service.PlaySmartPlaylistAsync(emptyPlaylist)).Should().BeFalse();
        lookup.SetResult(_testSongs[1]);
        await change;
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        _service.PlayOrder.Should().Equal(Ids(_testSongs));
        _service.NextTrackId.Should().Be(_testSongs[1].Id);
        _service.CurrentListenHistoryId.Should().Be(101L);
        await _library.Listening.DidNotReceiveWithAnyArgs().FinalizeListenSessionAsync(default, default, default);
    }

    [Fact]
    public async Task PlaySmartPlaylistAsync_SupersededDuringItsQuery_EndsQuietlyWithoutReportingItEmpty()
    {
        var playlist = Guid.NewGuid();
        _smartPlaylists.GetMatchingSongIdsAsync(playlist, token: Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return new List<Guid>();
        });
        var playing = _service.PlaySmartPlaylistAsync(playlist);

        await _service.PlayAsync(_testSongs[1].Id);

        (await playing).Should().BeTrue();
        _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
    }

    [Fact]
    public async Task NextAsync_WhenTheNextSongIsRemovedWhileItOpens_KeepsPlayingAndAbandonsItsListen()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        var listen = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, Arg.Any<PlaybackContext>()).Returns(listen.Task);
        var next = _service.NextAsync();

        await _service.RemoveFromQueueAsync(_testSongs[1].Id);
        listen.SetResult(202L);
        await next;
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        _service.CurrentListenHistoryId.Should().Be(101L);
        await _audioPlayer.DidNotReceive().StopAsync();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(202L, TimeSpan.Zero, PlaybackEndReason.PausedAndAbandoned);
        await _library.Listening.DidNotReceive().FinalizeListenSessionAsync(101L, Arg.Any<TimeSpan>(), Arg.Any<PlaybackEndReason>());
    }

    [Fact]
    public async Task PlayPauseAsync_WhileTheNextSongIsOpening_PausesTheCurrentOneInsteadOfStopping()
    {
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.IsPlaying.Returns(true);
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(lookup.Task);
        var next = _service.NextAsync();

        await _service.PlayPauseAsync();
        lookup.SetResult(_testSongs[1]);
        await next;

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        await _audioPlayer.Received(1).PauseAsync();
        await _audioPlayer.DidNotReceive().StopAsync();
        await _audioPlayer.DidNotReceive().LoadAsync(_testSongs[1], Arg.Any<Uri?>());
    }

    [Fact]
    public async Task PlaybackEnded_WhileAnotherTrackIsLoading_DoesNotSkipTheRequestedTrack()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        await _service.PlayAsync(Ids(_testSongs));
        var release = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(release.Task);
        var next = _service.NextAsync();

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        release.SetResult(_testSongs[1]);
        await next;
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().Be(_testSongs[1]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[1]);
        await _audioPlayer.DidNotReceive().LoadAsync(_testSongs[2]);
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            101L, TimeSpan.FromMinutes(3), PlaybackEndReason.Finished);
    }

    [Fact]
    public async Task PlaybackEnded_DuringARequestThatPlaysNothing_MovesOnOnceTheRequestCompletes()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        var matches = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playlist = Guid.NewGuid();
        _smartPlaylists.GetMatchingSongIdsAsync(playlist, token: Arg.Any<CancellationToken>()).Returns(matches.Task);
        var playing = _service.PlaySmartPlaylistAsync(playlist);

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        matches.SetResult([]);
        (await playing).Should().BeFalse();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
        await _library.Listening.Received(1).FinalizeListenSessionAsync(101L, Arg.Any<TimeSpan>(), PlaybackEndReason.Finished);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearingOrRemovingTheCurrentSong_WhenItFinishesAfterNewPlayback_PreservesNewSelection(bool removeCurrent)
    {
        await _service.PlayAsync(Ids(_testSongs));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.StopAsync().Returns(release.Task);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(async _ => { await release.Task; return (Song?)_testSongs[1]; });
        var oldRequest = removeCurrent
            ? _service.RemoveFromQueueAsync(_testSongs[0].Id)
            : _service.ClearQueueAsync();

        await _service.PlayAsync(_testSongs[3].Id);
        release.SetResult();
        await oldRequest;

        _service.CurrentTrack.Should().Be(_testSongs[3]);
        _service.PlayOrder.Should().Equal(_testSongs[3].Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlaybackEnded_WhenFinalizationIsDelayed_DoesNotAdvanceAfterNewRequestOrDisposal(bool dispose)
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.FinalizeListenSessionAsync(101L, Arg.Any<TimeSpan>(), PlaybackEndReason.Finished)
            .Returns(release.Task);
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        var disposal = dispose ? _service.DisposeAsync().AsTask() : Task.CompletedTask;
        if (!dispose) await _service.PlayQueueItemAsync(_testSongs[3].Id);
        _audioPlayer.ClearReceivedCalls();

        release.SetResult();
        await disposal;
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
        await _audioPlayer.DidNotReceive().PlayAsync();
        if (!dispose) _service.CurrentTrack.Should().Be(_testSongs[3]);
    }

    [Fact]
    public async Task DisposeAsync_WaitsForLateListenSessionAndFinalizesIt()
    {
        var release = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(release.Task);
        var playback = _service.PlayAsync(_testSongs[0].Id);
        var disposal = _service.DisposeAsync().AsTask();
        disposal.IsCompleted.Should().BeFalse();

        release.SetResult(42);
        await Task.WhenAll(playback, disposal);

        await _library.Listening.Received(1).FinalizeListenSessionAsync(42, TimeSpan.Zero, PlaybackEndReason.PausedAndAbandoned);
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
    }

    [Fact]
    public async Task PlayTransientFileAsync_LimitsTaggedReplayGainToTheExternalFilesPeak()
    {
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        const string path = @"C:\temp\external.flac";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata
        {
            ReplayGainTrackGain = 10,
            ReplayGainTrackPeak = 0.5
        }));

        await _service.PlayTransientFileAsync(path);

        await _audioPlayer.Received(1).SetReplayGainAsync(Arg.Is<double>(gain => Math.Abs(gain - 6.021) < 0.001));
    }

    [Fact]
    public async Task PlayTransientFileAsync_AfterNormalizedTrack_ResetsReplayGain()
    {
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        _testSongs[0].ReplayGainTrackGain = -6;
        await _service.PlayAsync(_testSongs[0].Id);
        const string path = "C:\\temp\\external.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata { Title = "External" }));

        await _service.PlayTransientFileAsync(path);

        Received.InOrder(() =>
        {
            _audioPlayer.SetReplayGainAsync(-6);
            _audioPlayer.SetReplayGainAsync(0);
        });
    }

    [Fact]
    public async Task PlayAsync_WhenNoQueuedSongCanBeFound_GivesUpRatherThanCircleARepeatingQueue()
    {
        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);
        _library.Reader.GetSongByIdAsync(Arg.Any<Guid>()).Returns(async _ =>
        {
            await Task.Yield();
            return (Song?)null;
        });

        await _service.PlayAsync([Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]).WaitAsync(TimeSpan.FromSeconds(5));

        _service.CurrentTrack.Should().BeNull();
        await _library.Reader.Received(20).GetSongByIdAsync(Arg.Any<Guid>());
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
    }

    [Fact]
    public async Task ReplayGain_IsLimitedSoTheTracksPeakDoesNotClip()
    {
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        _testSongs[0].ReplayGainTrackGain = 6;
        _testSongs[0].ReplayGainTrackPeak = 0.5;

        await _service.PlayAsync(_testSongs[0].Id);

        await _audioPlayer.Received(1).SetReplayGainAsync(6);
        _testSongs[1].ReplayGainTrackGain = 6;
        _testSongs[1].ReplayGainTrackPeak = 0.9;
        await _service.PlayAsync(_testSongs[1].Id);
        await _audioPlayer.Received(1).SetReplayGainAsync(Arg.Is<double>(gain => Math.Abs(gain - 0.915) < 0.001));
    }

    [Fact]
    public async Task SavePlaybackStateAsync_WhenStopped_PreservesQueuePosition()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs), 3);
        await _service.StopAsync();

        await _service.SavePlaybackStateAsync();

        await _playbackStateStore.Received().SaveAsync(Arg.Is<PlaybackState>(state =>
            !state.IsLoaded && state.PositionId == _testSongs[3].Id));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task InitializeAsync_WithoutSessionRestore_SkipsReadingTheSavedQueue(bool restoreLastSession, bool enabled)
    {
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, enabled);

        await _service.InitializeAsync(restoreLastSession);

        await _playbackStateStore.DidNotReceive().LoadAsync();
        await _audioPlayer.Received(1).SetVolumeAsync(Arg.Any<double>());
    }

    [Fact]
    public async Task InitializeAsync_WhenDisposedDuringSessionFileRead_DoesNotTouchAudio()
    {
        var release = new TaskCompletionSource<PlaybackState?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _playbackStateStore.LoadAsync().Returns(release.Task);
        var initialization = _service.InitializeAsync();
        var disposal = _service.DisposeAsync().AsTask();
        release.SetResult(null);

        await Task.WhenAll(initialization, disposal);

        await _audioPlayer.DidNotReceive().SetVolumeAsync(Arg.Any<double>());
    }

    [Fact]
    public async Task PlayPauseAsync_AfterSessionRestore_StartsListenBeforePlaying()
    {
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = [_testSongs[0].Id],
            PositionId = _testSongs[0].Id,
            IsLoaded = true
        });
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(52L);
        await _service.InitializeAsync();
        _service.CurrentListenHistoryId.Should().BeNull();

        await _service.PlayPauseAsync();

        _service.CurrentListenHistoryId.Should().Be(52L);
        Received.InOrder(() =>
        {
            _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>());
            _audioPlayer.PlayAsync();
        });
    }

    [Fact]
    public async Task ReplayGain_UntaggedSong_UsesTheMetadataAlreadyLoadedForPlayback()
    {
        var song = _testSongs[0];
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);

        await _service.PlayAsync(song.Id);

        await _library.Reader.Received(1).GetSongByIdAsync(song.Id);
        await _audioPlayer.Received(1).SetReplayGainAsync(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-3d)]
    public async Task ReplayGain_ReenabledAfterAScan_AppliesTheNewGainAndPeakToTheCurrentSong(double? previousGain)
    {
        var song = _testSongs[0];
        song.ReplayGainTrackGain = previousGain;
        song.ReplayGainTrackPeak = 0.25;
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        await _service.PlayAsync(song.Id);
        _settingsService.Set(PlaybackSettings.VolumeNormalization, false);
        _library.Reader.GetSongByIdAsync(song.Id).Returns(new Song
        {
            Id = song.Id,
            ReplayGainTrackGain = 8,
            ReplayGainTrackPeak = 0.5
        });

        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.Received(1).SetReplayGainAsync(Arg.Is<double>(gain => Math.Abs(gain - 6.021) < 0.001));
    }

    [Fact]
    public async Task ReplayGain_FirstPlayAfterRestore_UsesTagsEditedWhileStopped()
    {
        var song = _testSongs[0];
        song.ReplayGainTrackGain = 3;
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        await RestoreAtAsync(20);
        _library.Reader.GetSongByIdAsync(song.Id).Returns(new Song { Id = song.Id, ReplayGainTrackGain = -5 });

        await _service.PlayPauseAsync();

        await _audioPlayer.Received(1).SetReplayGainAsync(-5);
    }

    [Fact]
    public async Task ReplayGain_WhenDisabledDuringDatabaseRead_DoesNotApplyLateGain()
    {
        var release = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.ClearReceivedCalls();
        _library.Reader.GetSongByIdAsync(_testSongs[0].Id).Returns(release.Task);
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);

        _settingsService.Set(PlaybackSettings.VolumeNormalization, false);
        release.SetResult(new Song { Id = _testSongs[0].Id, ReplayGainTrackGain = -6 });
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.Received(1).SetReplayGainAsync(0);
        await _audioPlayer.DidNotReceive().SetReplayGainAsync(-6);
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_WhenClearedDuringMetadataRead_DoesNotRepopulateQueue()
    {
        const string path = "C:\\temp\\late.mp3";
        var release = new TaskCompletionSource<SongFileMetadata>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataService.ExtractMetadataAsync(path).Returns(release.Task);
        var adding = _service.AddTransientFilesToQueueAsync([path]);

        await _service.ClearQueueAsync();
        release.SetResult(Extracted(new SongFileMetadata { Title = "Late" }));
        await adding;

        _service.PlayOrder.Should().BeEmpty();
        _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_WhenTheQueueChangesWhileFilesAreRead_KeepsTheFilesAlreadyRead()
    {
        const string firstPath = "C:\\temp\\first.mp3";
        const string secondPath = "C:\\temp\\second.mp3";
        var release = new TaskCompletionSource<SongFileMetadata>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataService.ExtractMetadataAsync(firstPath).Returns(Extracted(new SongFileMetadata { Title = "First" }));
        _metadataService.ExtractMetadataAsync(secondPath).Returns(release.Task);
        await _service.PlayAsync(Ids(_testSongs.Take(2)));
        var adding = _service.AddTransientFilesToQueueAsync([firstPath, secondPath]);

        await _service.AddRangeToQueueAsync([_testSongs[2].Id]);
        release.SetResult(Extracted(new SongFileMetadata { Title = "Second" }));
        await adding;

        var addedIds = _service.PlayOrder.TakeLast(2).ToList();
        var songs = await _service.GetQueueSongsAsync(addedIds);
        addedIds.Select(id => songs.GetValueOrDefault(id)?.Title).Should().Equal("First", "Second");
    }

    [Fact]
    public async Task AddTransientFilesToQueueAsync_WithConcurrentSamePath_AddsOneTrack()
    {
        const string path = "C:\\temp\\same.mp3";
        var release = new TaskCompletionSource<SongFileMetadata>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataService.ExtractMetadataAsync(path).Returns(release.Task, Task.FromResult(Extracted(new SongFileMetadata { Title = "First" })));
        var first = _service.AddTransientFilesToQueueAsync([path]);
        await _service.AddTransientFilesToQueueAsync([path]);

        release.SetResult(Extracted(new SongFileMetadata { Title = "Late" }));
        await first;

        _service.PlayOrder.Should().ContainSingle();
        _service.CurrentTrack!.Title.Should().Be("First");
    }

    [Fact]
    public void AudioPlayerVolumeChange_ShowsAndSavesTheVolumeAndMuteThePlayerReports()
    {
        var shown = 0;
        _service.VolumeStateChanged += () => shown++;
        _audioPlayer.Volume.Returns(0.33);
        _audioPlayer.IsMuted.Returns(true);

        _audioPlayer.VolumeChanged += Raise.Event<Action>();

        shown.Should().Be(1);
        _settingsService.Get(PlaybackSettings.Volume).Should().Be(0.33);
        _settingsService.Get(PlaybackSettings.IsMuted).Should().BeTrue();
    }

    [Fact]
    public async Task DisablingRestoreDuringASaveClearsTheCompletedWriteAndReenablingSavesAFreshQueue()
    {
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _playbackStateStore.SaveAsync(Arg.Any<PlaybackState>()).Returns(writing.Task);
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var saving = _service.SavePlaybackStateAsync();
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, false);
        _playbackStateStore.DidNotReceive().Clear();
        writing.SetResult();
        await saving;
        await _service.AwaitPendingOperationsAsync();
        _playbackStateStore.Received().Clear();

        await _service.NextAsync();
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, true);
        await _service.AwaitPendingOperationsAsync();
        await _playbackStateStore.Received().SaveAsync(Arg.Is<PlaybackState>(s =>
            s.PositionId == _testSongs[1].Id && s.PlaybackQueueTrackIds.Count == _testSongs.Count));
    }

    [Fact]
    public async Task SavePlaybackStateAsync_WhenRestoringIsOff_ClearsTheSavedSession()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _settingsService.Set(PlaybackSettings.RestorePlaybackState, false);

        await _service.SavePlaybackStateAsync();

        _playbackStateStore.Received(1).Clear();
        await _playbackStateStore.DidNotReceive().SaveAsync(Arg.Any<PlaybackState>());
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public async Task SetPlaybackRateAsync_IgnoresInvalidRates(double rate)
    {
        await _service.SetPlaybackRateAsync(rate);

        await _audioPlayer.DidNotReceive().SetPlaybackRateAsync(Arg.Any<double>());
        _service.PlaybackRate.Should().Be(1.0);
    }
}
