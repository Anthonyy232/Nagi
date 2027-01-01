using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Backup;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Scrobbling;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Core.Tests.Backup;

public class AppDataResetTests : IDisposable
{
    private readonly DirectoryInfo _localFolder = Directory.CreateTempSubdirectory("Nagi-reset-");
    private readonly PathConfiguration _paths;
    private readonly ICredentialLockerService _credentials = Substitute.For<ICredentialLockerService>();
    private readonly Dictionary<string, object> _storedSettings = new() { ["PlaybackVolume"] = 0.5 };
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly IListenBrainzAccount _listenBrainzAccount = Substitute.For<IListenBrainzAccount>();
    private readonly IAutoLaunchService _autoLaunch = Substitute.For<IAutoLaunchService>();
    private readonly ILibraryReset _libraryReset = Substitute.For<ILibraryReset>();
    private readonly AppDataReset _reset;

    public AppDataResetTests()
    {
        _paths = PathConfiguration.ForLocalFolder(_localFolder.FullName);
        var store = Substitute.For<ISettingsStore>();
        store.Values.Returns(_storedSettings);
        _reset = new AppDataReset(_playback, TestSettings.Create(_storedSettings), _listenBrainzAccount, _autoLaunch, _libraryReset,
            store, _paths, new FileSystemService(), _credentials, NullLogger<AppDataReset>.Instance);

        File.WriteAllText(_paths.PlaybackStateFilePath, "{}");
        File.WriteAllText(_paths.PlaybackPositionFilePath, "{}");
        foreach (var folder in new[] { _paths.AlbumArtCachePath, _paths.ArtistImageCachePath, _paths.PlaylistImageCachePath,
                     _paths.LrcCachePath, _paths.RomanizationPacksPath })
            File.WriteAllText(Path.Combine(folder, "cached"), "data");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _localFolder.Delete(true);
    }

    [Fact]
    public async Task Reset_ClearsTheQueueAccountsSettingsAndLibrary_AndDeletesTheSessionAndPacks()
    {
        var storedSettingCounts = new List<int>();
        _listenBrainzAccount.When(account => account.Disconnect()).Do(_ => RecordStoredSettingCount(storedSettingCounts));
        _libraryReset.ClearAllLibraryDataAsync().Returns(_ => RecordStoredSettingCount(storedSettingCounts));

        await _reset.ResetAsync();

        Received.InOrder(() =>
        {
            _playback.ClearQueueAsync();
            _listenBrainzAccount.Disconnect();
            _libraryReset.ClearAllLibraryDataAsync();
            _autoLaunch.SetEnabledAsync(false);
        });
        storedSettingCounts.Should().Equal(1, 0);
        File.Exists(_paths.PlaybackStateFilePath).Should().BeFalse();
        File.Exists(_paths.PlaybackPositionFilePath).Should().BeFalse();
        Directory.Exists(_paths.RomanizationPacksPath).Should().BeFalse();
    }

    [Fact]
    public async Task Reset_WhenLaunchAtSignInCannotBeTurnedOff_StillClearsTheLibraryAndItsServerSignIns()
    {
        _autoLaunch.SetEnabledAsync(false).ThrowsAsync(new ArgumentException("No startup task"));

        await _reset.ResetAsync();

        await _libraryReset.Received(1).ClearAllLibraryDataAsync();
    }

    [Fact]
    public async Task Reset_WhenTheServicesFail_DeletesEveryDataFileButTheLogs()
    {
        var original = new[] { "nagi.db", "playback_state.json", "album.mp3" };
        foreach (var name in original) File.WriteAllText(Path.Combine(_localFolder.FullName, name), name);
        _playback.ClearQueueAsync().ThrowsAsync(new IOException("locked"));
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = _paths.DatabasePath, Pooling = true }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE SavedData (Value TEXT); INSERT INTO SavedData VALUES ('old');";
            command.ExecuteNonQuery();
        }
        File.WriteAllText(_paths.DatabasePath + "-journal", "old rollback journal");

        await _reset.ResetAsync();

        _credentials.Received(1).ClearProfile();
        foreach (var name in original) File.ReadAllText(Path.Combine(_localFolder.FullName, name)).Should().Be(name);
        _storedSettings.Should().BeEmpty();
        Directory.GetFileSystemEntries(_paths.AppDataRoot).Should().Equal(_paths.LogsDirectory);
    }

    [Fact]
    public async Task Reset_DoesNotRecursivelyDeleteADirectoryAtAPlaybackFilePath()
    {
        File.Delete(_paths.PlaybackStateFilePath);
        Directory.CreateDirectory(_paths.PlaybackStateFilePath);
        var unrelated = Path.Combine(_paths.PlaybackStateFilePath, "unrelated.txt");
        File.WriteAllText(unrelated, "preserve");

        await _reset.ResetAsync();

        File.ReadAllText(unrelated).Should().Be("preserve");
        File.Exists(_paths.PlaybackPositionFilePath).Should().BeFalse();
    }

    [Fact]
    public async Task Reset_WhenTheDatabaseCannotBeDeleted_KeepsItsJournals()
    {
        _libraryReset.ClearAllLibraryDataAsync().ThrowsAsync(new IOException("locked"));
        File.WriteAllText(_paths.DatabasePath, "locked database");
        var journals = new[] { "-wal", "-shm", "-journal" };
        foreach (var suffix in journals) File.WriteAllText(_paths.DatabasePath + suffix, suffix);

        using (File.Open(_paths.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.None))
            await _reset.ResetAsync();

        File.ReadAllText(_paths.DatabasePath).Should().Be("locked database");
        foreach (var suffix in journals) File.ReadAllText(_paths.DatabasePath + suffix).Should().Be(suffix);
    }

    private Task RecordStoredSettingCount(List<int> counts)
    {
        counts.Add(_storedSettings.Count);
        return Task.CompletedTask;
    }
}
