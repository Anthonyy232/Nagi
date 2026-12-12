using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Library;
using NSubstitute;
using Nagi.Core.Model;
using Nagi.Core.Scanning;
using Xunit;

namespace Nagi.Core.Tests.Scanning;

public sealed class LibraryFolderWatcherTests : IDisposable
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    private readonly string _root = Directory.CreateTempSubdirectory("nagi-watch-").FullName;
    private readonly ILibraryReader _reader = Substitute.For<ILibraryReader>();
    private readonly ILibraryNotifier _notifier = Substitute.For<ILibraryNotifier>();
    private readonly ILibraryFolderService _folderService = Substitute.For<ILibraryFolderService>();
    private readonly SchedulingTimeProvider _time = new();
    private readonly List<Folder> _folders = new();
    private readonly LibraryFolderWatcher _watcher;

    public LibraryFolderWatcherTests()
    {
        _reader.GetRootFoldersOnDiskAsync(Arg.Any<CancellationToken>()).Returns(_ => _folders.ToList());
        _folderService.RefreshFolderInBackgroundAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _watcher = new LibraryFolderWatcher(_reader, _notifier, _folderService, NullLogger<LibraryFolderWatcher>.Instance, _time);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task AddingAudioFiles_RefreshesTheFolderOnceAfterItGoesQuiet()
    {
        var folder = StartWatching(_root);

        for (var i = 0; i < 5; i++)
            await File.WriteAllTextAsync(Path.Combine(_root, $"song{i}.mp3"), "audio");
        await _time.Scheduled.WaitAsync(EventTimeout);

        _time.Advance(LibraryFolderWatcher.QuietPeriod - TimeSpan.FromTicks(1));
        await _folderService.DidNotReceiveWithAnyArgs().RefreshFolderInBackgroundAsync(default);
        await AdvanceUntilRefreshedAsync();
        await _folderService.Received(1).RefreshFolderInBackgroundAsync(folder.Id, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Album")]
    [InlineData("Artist.Vol1")]
    public async Task DeletingASubfolder_RefreshesTheFolder(string name)
    {
        var album = Directory.CreateDirectory(Path.Combine(_root, name));
        var folder = StartWatching(_root);

        album.Delete();
        await _time.Scheduled.WaitAsync(EventTimeout);
        _time.Advance(LibraryFolderWatcher.QuietPeriod);

        await _folderService.Received(1).RefreshFolderInBackgroundAsync(folder.Id, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("track.FLAC", "notes.txt")]
    [InlineData("notes.txt", "track.FLAC")]
    public async Task RenamingToOrFromAudio_RefreshesTheFolder(string before, string after)
    {
        var original = Path.Combine(_root, before);
        await File.WriteAllTextAsync(original, "audio");
        var folder = StartWatching(_root);

        File.Move(original, Path.Combine(_root, after));
        await _time.Scheduled.WaitAsync(EventTimeout);
        await AdvanceUntilRefreshedAsync();

        await _folderService.Received(1).RefreshFolderInBackgroundAsync(folder.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FolderThatCantBeWatched_DoesNotStopTheOthersBeingWatched()
    {
        _folders.Add(new Folder { Name = "Offline", Path = Path.Combine(_root, "not-connected") });
        var folder = StartWatching(_root);

        await File.WriteAllTextAsync(Path.Combine(_root, "song.mp3"), "audio");
        await _time.Scheduled.WaitAsync(EventTimeout);
        await AdvanceUntilRefreshedAsync();

        await _folderService.Received(1).RefreshFolderInBackgroundAsync(folder.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddedLibraryFolder_IsWatchedToo()
    {
        StartWatching(_root);
        var second = Directory.CreateDirectory(Path.Combine(_root, "..", Path.GetFileName(_root) + "-second")).FullName;
        try
        {
            var added = new Folder { Name = "Second", Path = second };
            _folders.Add(added);
            _notifier.Changed += Raise.Event<EventHandler<LibraryChange>>(_notifier, new LibraryChange(LibraryChangeKind.RootAdded, added.Id));
            await File.WriteAllTextAsync(Path.Combine(second, "song.flac"), "audio");
            await _time.Scheduled.WaitAsync(EventTimeout);
            await AdvanceUntilRefreshedAsync();

            await _folderService.Received(1).RefreshFolderInBackgroundAsync(added.Id, Arg.Any<CancellationToken>());
        }
        finally
        {
            _watcher.Dispose();
            Directory.Delete(second, recursive: true);
        }
    }

    [Fact]
    public async Task FolderAddedWhileAnOlderSyncIsQuerying_StaysWatched()
    {
        var root = new Folder { Name = "Root", Path = _root };
        _folders.Add(root);
        var startupQuery = new TaskCompletionSource<IReadOnlyList<Folder>>();
        _reader.GetRootFoldersOnDiskAsync(Arg.Any<CancellationToken>())
            .Returns(_ => startupQuery.Task, _ => Task.FromResult<IReadOnlyList<Folder>>(_folders.ToList()));
        _watcher.Start();

        var added = new Folder { Name = "Second", Path = Directory.CreateDirectory(Path.Combine(_root, "Second")).FullName };
        _folders.Add(added);
        _notifier.Changed += Raise.Event<EventHandler<LibraryChange>>(_notifier, new LibraryChange(LibraryChangeKind.RootAdded, added.Id));
        startupQuery.SetResult([root]);
        await _time.SecondFolderWatched.WaitAsync(EventTimeout);

        _time.UnwatchedFolders.Should().Be(0);
    }

    private async Task AdvanceUntilRefreshedAsync()
    {
        while (true)
        {
            var rearmed = _time.NextRearm();
            _time.Advance(LibraryFolderWatcher.QuietPeriod);
            if (_folderService.ReceivedCalls().Any()) return;
            await rearmed.WaitAsync(EventTimeout);
        }
    }

    private Folder StartWatching(string path)
    {
        var folder = new Folder { Name = Path.GetFileName(path), Path = path };
        _folders.Add(folder);
        _watcher.Start();
        return folder;
    }

    private sealed class SchedulingTimeProvider : FakeTimeProvider
    {
        private readonly TaskCompletionSource _scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _secondFolderWatched = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _rearmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _created;
        private int _disposed;

        public Task Scheduled => _scheduled.Task;

        public Task NextRearm()
        {
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _rearmed, next);
            return next.Task;
        }

        public Task SecondFolderWatched => _secondFolderWatched.Task;

        public int UnwatchedFolders => Volatile.Read(ref _disposed);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new SignallingTimer(base.CreateTimer(callback, state, dueTime, period), this);
            if (Interlocked.Increment(ref _created) == 2) _secondFolderWatched.TrySetResult();
            return timer;
        }

        private sealed class SignallingTimer(ITimer timer, SchedulingTimeProvider owner) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                var changed = timer.Change(dueTime, period);
                owner._scheduled.TrySetResult();
                Volatile.Read(ref owner._rearmed).TrySetResult();
                return changed;
            }

            public void Dispose()
            {
                Interlocked.Increment(ref owner._disposed);
                timer.Dispose();
            }

            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }
}
