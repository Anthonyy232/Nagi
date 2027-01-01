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

        foreach (var file in _paths.PlaybackFiles()) TryDeleteFile(file);
        TryDeleteDirectory(_paths.RomanizationPacksPath);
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
        if (TryDeleteFile(_paths.DatabasePath))
            foreach (var file in ProfilePaths.DatabaseSidecars(_paths.DatabasePath))
                TryDeleteFile(file);

        foreach (var folder in _paths.LibraryDirectories()) TryDeleteDirectory(folder);
    }

    private bool TryDeleteFile(string path)
    {
        try
        {
            _fileSystem.DeleteFile(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete {Path} during the reset.", path);
            return false;
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (_fileSystem.DirectoryExists(path)) _fileSystem.DeleteDirectory(path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete {Path} during the reset.", path);
        }
    }
}
