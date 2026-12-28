using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;

namespace Nagi.Core.Backup;

public sealed class AppDataReset : IAppDataReset
{
    private readonly IMusicPlaybackService _playback;
    private readonly SettingsService _settings;
    private readonly IListenBrainzAccount _listenBrainzAccount;
    private readonly IAutoLaunchService _autoLaunch;
    private readonly ILibraryReset _libraryReset;
    private readonly ISettingsStore _settingsStore;
    private readonly ICredentialLockerService _credentials;
    private readonly IPathConfiguration _paths;
    private readonly IFileSystemService _fileSystem;
    private readonly ILogger<AppDataReset> _logger;

    public AppDataReset(IMusicPlaybackService playback, SettingsService settings, IListenBrainzAccount listenBrainzAccount,
        IAutoLaunchService autoLaunch, ILibraryReset libraryReset, ISettingsStore settingsStore, IPathConfiguration paths,
        IFileSystemService fileSystem, ICredentialLockerService credentials, ILogger<AppDataReset> logger)
    {
        _playback = playback;
        _settings = settings;
        _listenBrainzAccount = listenBrainzAccount;
        _autoLaunch = autoLaunch;
        _libraryReset = libraryReset;
        _settingsStore = settingsStore;
        _credentials = credentials;
        _paths = paths;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    public async Task ResetAsync()
    {
        _logger.LogInformation("Resetting all application data.");
        try
        {
            await _playback.ClearQueueAsync();
            _listenBrainzAccount.Disconnect();
            _settings.ResetToDefaults();
            await _libraryReset.ClearAllLibraryDataAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Resetting through the services failed. Deleting the data files instead.");
            DeleteFilesDirectly();
        }

        _credentials.ClearProfile();
        try
        {
            await _autoLaunch.SetEnabledAsync(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not disable launch at sign-in.");
        }

        TryDelete(_paths.PlaybackStateFilePath);
        TryDelete(_paths.PlaybackPositionFilePath);
        TryDelete(_paths.RomanizationPacksPath);
    }

    private void DeleteFilesDirectly()
    {
        try
        {
            _settingsStore.Values.Clear();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear the settings store during the reset.");
        }

        SqliteConnection.ClearAllPools();
        if (TryDelete(_paths.DatabasePath))
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                TryDelete(_paths.DatabasePath + suffix);

        foreach (var folder in _paths.LibraryCacheFolders) TryDelete(folder);
    }

    private bool TryDelete(string path)
    {
        try
        {
            if (_fileSystem.DirectoryExists(path)) _fileSystem.DeleteDirectory(path, true);
            else _fileSystem.DeleteFile(path);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete {Path} during the reset.", path);
            return false;
        }
    }
}
