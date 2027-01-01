using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Metadata;

namespace Nagi.Core.Scanning;

public sealed class LibraryFolderWatcher : IDisposable
{
    private readonly ILibraryReader _libraryReader;
    private readonly ILibraryNotifier _libraryNotifier;
    private readonly ILibraryFolderService _folderService;
    private readonly ILogger<LibraryFolderWatcher> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly CancellationToken _shutdownToken;
    private readonly SemaphoreSlim _syncTurn = new(1, 1);
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, WatchedFolder> _folders = new();

    public LibraryFolderWatcher(ILibraryReader libraryReader, ILibraryNotifier libraryNotifier, ILibraryFolderService folders,
        ILogger<LibraryFolderWatcher> logger, TimeProvider? timeProvider = null)
    {
        _libraryReader = libraryReader;
        _libraryNotifier = libraryNotifier;
        _folderService = folders;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _shutdownToken = _shutdownCts.Token;
    }

    internal static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(3);

    public void Start()
    {
        _libraryNotifier.Changed += OnLibraryChanged;
        _ = SyncFoldersAsync();
    }

    public void Dispose()
    {
        if (_shutdownToken.IsCancellationRequested) return;
        _libraryNotifier.Changed -= OnLibraryChanged;
        _shutdownCts.Cancel();
        lock (_lock)
        {
            foreach (var folder in _folders.Values) folder.Dispose();
            _folders.Clear();
        }
        _shutdownCts.Dispose();
    }

    private void OnLibraryChanged(object? sender, LibraryChange change)
    {
        if (change.AffectsRoots)
            _ = SyncFoldersAsync();
    }

    private async Task SyncFoldersAsync()
    {
        try
        {
            await _syncTurn.WaitAsync(_shutdownToken).ConfigureAwait(false);
            try
            {
                var roots = await _libraryReader.GetRootFoldersOnDiskAsync(_shutdownToken).ConfigureAwait(false);

                lock (_lock)
                {
                    if (_shutdownToken.IsCancellationRequested) return;

                    foreach (var id in _folders.Keys.Except(roots.Select(f => f.Id)).ToList())
                    {
                        _folders[id].Dispose();
                        _folders.Remove(id);
                    }

                    foreach (var folder in roots.Where(f => !_folders.ContainsKey(f.Id)))
                    {
                        var watched = TryWatch(folder.Id, folder.Path);
                        if (watched is not null) _folders[folder.Id] = watched;
                    }
                }
            }
            finally
            {
                _syncTurn.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update the watched library folders.");
        }
    }

    private WatchedFolder? TryWatch(Guid folderId, string path)
    {
        var watched = new WatchedFolder(path,
            _timeProvider.CreateTimer(_ => _ = RefreshAsync(folderId), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        try
        {
            watched.Start((_, e) => _logger.LogWarning(e.GetException(),
                "Watcher for library folder {FolderPath} reported an error.", path));
            _logger.LogDebug("Watching library folder {FolderPath} for changes.", path);
            return watched;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            watched.Dispose();
            _logger.LogWarning(ex, "Cannot watch library folder {FolderPath} for changes.", path);
            return null;
        }
    }

    private async Task RefreshAsync(Guid folderId)
    {
        try
        {
            _logger.LogDebug("Refreshing library folder {FolderId} after file changes.", folderId);
            await _folderService.RefreshFolderInBackgroundAsync(folderId, _shutdownToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException) when (_shutdownToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Background refresh of library folder {FolderId} failed.", folderId);
        }
    }

    private sealed class WatchedFolder(string path, ITimer timer) : IDisposable
    {
        private readonly FileSystemWatcher _files = new();
        private readonly FileSystemWatcher _directories = new();

        public void Start(ErrorEventHandler logError)
        {
            _files.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            _files.Changed += OnChange;
            _directories.NotifyFilter = NotifyFilters.DirectoryName;

            foreach (var watcher in new[] { _files, _directories })
            {
                watcher.Path = path;
                watcher.IncludeSubdirectories = true;
                watcher.InternalBufferSize = 64 * 1024;
                watcher.Created += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnChange;
                watcher.Error += logError;
                watcher.Error += (_, _) => ScheduleRefresh();
                watcher.EnableRaisingEvents = true;
            }
        }

        private void OnChange(object sender, FileSystemEventArgs args)
        {
            if (sender == _directories || FileExtensions.IsMusicFile(args.FullPath) ||
                args is RenamedEventArgs renamed && FileExtensions.IsMusicFile(renamed.OldFullPath))
                ScheduleRefresh();
        }

        private void ScheduleRefresh()
        {
            try
            {
                timer.Change(QuietPeriod, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _files.Dispose();
            _directories.Dispose();
            timer.Dispose();
        }
    }
}
