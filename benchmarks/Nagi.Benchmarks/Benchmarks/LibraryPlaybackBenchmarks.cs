using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Player;
using NSubstitute;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class LibraryPlaybackBenchmarks : IDisposable
{
    private const int SongCount = 100_000;
    private const int PlaylistSize = 10_000;
    private LibraryBenchmarkFixture _fixture = null!;
    private Guid _folderId;
    private Guid _playlistId;
    private Guid[] _shuffled = [];
    private Guid[] _forward = [];
    private Guid[] _backward = [];
    private string[] _paths = [];
    private ServerPlaylist[] _serverPlaylists = [];
    private bool _reversed;
    private ArraySegment<Guid> _upcoming;
    private PlaybackQueueCollection? _panel;
    private string _durationAfterAdvance = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture();
        await _fixture.CreateQueryLibraryAsync(SongCount);
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        _folderId = await context.Folders.Select(folder => folder.Id).SingleAsync();
        var songs = context.Songs.OrderBy(song => song.Title);
        _shuffled = await songs.Select(song => song.Id).ToArrayAsync();
        _paths = await songs.Select(song => song.FilePath).Take(1_000).ToArrayAsync();
        _forward = _shuffled[..PlaylistSize];
        _backward = _forward.Reverse().ToArray();
        new Random(42).Shuffle(_shuffled);
        _playlistId = (await _fixture.Playlists.CreatePlaylistAsync("Road trip")).Id;
        await _fixture.Playlists.AddSongsToPlaylistAsync(_playlistId, _forward);
        await context.Songs.Where(song => song.Title.StartsWith("Track 00"))
            .ExecuteUpdateAsync(update => update.SetProperty(song => song.RemoteId, song => song.Title));
        _serverPlaylists = [new("remote", "Morning", null, await songs.Take(PlaylistSize).Select(song => song.Title).ToArrayAsync())];
        if (!await SyncUnchangedPlaylist() || await SyncUnchangedPlaylist() ||
            await context.PlaylistSongs.CountAsync(link => link.PlaylistId != _playlistId) != PlaylistSize)
            throw new InvalidOperationException("Server playlist sync was incomplete or not idempotent.");
        if (!await ReversePlaylist() || !(await ReadPlaylist()).SequenceEqual(_backward) ||
            !await ReversePlaylist() || !(await ReadPlaylist()).SequenceEqual(_forward))
            throw new InvalidOperationException("Local playlist order was not preserved.");
        var duration = TimeSpan.FromTicks(await songs.SumAsync(song => song.DurationTicks));
        if (!(await ResolvePaths()).SequenceEqual(_forward.Take(_paths.Length).Cast<Guid?>()) ||
            !(await ValidateQueue()).SetEquals(_shuffled) || await SumQueueDuration() != duration ||
            (await MixCandidates()).Count != SongCount || (await BuildUnheardMix()).Count != SongCount / 20)
            throw new InvalidOperationException("The seeded library did not produce the expected queue.");
        var page = await LoadQueuePage();
        if (page.Count != 128 || page.Values.Any(song => song.Genres.Count != 1 || song.SongArtists.Count == 0))
            throw new InvalidOperationException("The queue page is missing tracks or credits.");
        _durationAfterAdvance = DurationFormatter.Format(duration - page[_shuffled[0]].Duration);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _panel?.Dispose();
        _fixture.Dispose();
    }

    [IterationSetup(Target = nameof(AdvanceVisibleQueue))]
    public void ShowQueue()
    {
        _upcoming = _shuffled;
        if (_panel is not null)
        {
            _panel.Refresh();
            return;
        }

        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(_ => _upcoming);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(call =>
            _fixture.Reader.GetQueueSongsAsync(call.Arg<IEnumerable<Guid>>(), call.Arg<CancellationToken>()));
        playback.GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(call =>
            _fixture.Reader.GetSongsDurationAsync(call.Arg<IEnumerable<Guid>>(), call.Arg<CancellationToken>()));
        _panel = new PlaybackQueueCollection(playback, NullLogger.Instance);
        _panel.SetShowTotalDuration(true);
        _panel.SetActive(true);
    }

    [Benchmark]
    public void AdvanceVisibleQueue()
    {
        _upcoming = _upcoming.Slice(1);
        _panel!.Refresh();
    }

    [IterationCleanup(Target = nameof(AdvanceVisibleQueue))]
    public void VerifyAdvance()
    {
        if (_panel is not { HasLoadError: false, IsLoading: false } || _panel.TotalDurationText != _durationAfterAdvance ||
            !_panel.Select(row => row.Id).SequenceEqual(_shuffled.Skip(1).Take(128)))
            throw new InvalidOperationException("The visible songs or remaining duration did not advance with playback.");
    }

    [Benchmark]
    public Task<IReadOnlyList<Guid?>> ResolvePaths() => _fixture.Reader.GetSongIdsByFilePathsAsync(_paths);

    [Benchmark]
    public Task<IReadOnlySet<Guid>> ValidateQueue() => _fixture.Reader.GetExistingSongIdsAsync(_shuffled);

    [Benchmark]
    public Task<TimeSpan> SumQueueDuration() => _fixture.Reader.GetSongsDurationAsync(_shuffled);

    [Benchmark]
    public Task<IReadOnlyDictionary<Guid, Song>> LoadQueuePage() => _fixture.Reader.GetQueueSongsAsync(_shuffled.Take(128));

    [Benchmark]
    public Task<IReadOnlyList<MixCandidate>> MixCandidates() => _fixture.Listening.GetMixCandidatesAsync(_shuffled);

    [Benchmark]
    public async Task<List<Guid>> BuildUnheardMix() =>
        PlaybackMixBuilder.Build(await _fixture.Listening.GetMixCandidatesAsync(_shuffled, ShuffleMode.Unheard), ShuffleMode.Unheard);

    [Benchmark]
    public Task<List<Guid>> ReadPlaylist() =>
        _fixture.Reader.GetSongIdsAsync(new SongScope.Playlist(_playlistId), null, SongSortOrder.PlaylistOrder);

    [Benchmark]
    public Task<bool> ReversePlaylist()
    {
        _reversed = !_reversed;
        return _fixture.Playlists.UpdatePlaylistOrderAsync(_playlistId, _reversed ? _backward : _forward);
    }

    [Benchmark]
    public Task<bool> SyncUnchangedPlaylist() =>
        _fixture.Playlists.SyncServerPlaylistsAsync(_folderId, _serverPlaylists, CancellationToken.None);
}
