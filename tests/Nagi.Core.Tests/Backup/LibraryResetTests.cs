using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Model;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Backup;

public class LibraryResetTests : LibraryTestBase
{
    [Fact]
    public async Task RunWhileQuiet_TakesTheWriteLockOnlyOnceTheMetadataFetchHasStopped()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.Deezer);
        var artist = new Artist { Name = "Pending artist" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = new TaskCompletionSource<ServiceResult<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _deezerService.GetArtistImageUrlAsync(artist.Name, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            started.TrySetResult();
            return lookup.Task;
        });
        var fetch = _library.Artwork.StartMetadataBackgroundFetchAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var ranQuiet = false;

        var quiet = _library.Reset.RunWhileQuietAsync("test", () =>
        {
            ranQuiet = true;
            return Task.CompletedTask;
        });

        var writeLock = _library.WriteLock.WaitAsync(CancellationToken.None);
        var lockAvailable = writeLock.IsCompletedSuccessfully;
        var ranBeforeRelease = ranQuiet;
        lookup.SetResult(ServiceResult<string>.FromSuccessNotFound());
        await writeLock.WaitAsync(TimeSpan.FromSeconds(5));
        _library.WriteLock.Release();
        await Task.WhenAll(fetch, quiet).WaitAsync(TimeSpan.FromSeconds(5));
        lockAvailable.Should().BeTrue("the quiet step waits for the fetch before the write lock");
        ranBeforeRelease.Should().BeFalse();
        ranQuiet.Should().BeTrue();
    }

    [Fact]
    public async Task ClearAllLibraryDataAsync_WhenCalled_DeletesAllDataAndRecreatesDirectories()
    {
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var song = new Song
            {
                FilePath = @"C:\Music\song.mp3",
                Folder = new Folder { Name = "Test", Path = @"C:\Music" },
                Album = new Album { Title = "Album" },
                Genres = [new Genre { Name = "Genre" }],
                SongArtists = [new SongArtist { Artist = new Artist { Name = "Test Artist" } }]
            };
            context.ListenHistory.Add(new ListenHistory { Song = song });
            context.PlaylistSongs.Add(new PlaylistSong { Song = song, Playlist = new Playlist { Name = "Playlist" } });
            context.SmartPlaylists.Add(new SmartPlaylist
            {
                Name = "Favorites",
                Rules = [new SmartPlaylistRule { Field = SmartPlaylistField.Title, Operator = SmartPlaylistOperator.Contains, Value = "favorite" }]
            });
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);

        await _library.Reset.ClearAllLibraryDataAsync();

        await using (var assertContext = _dbHelper.ContextFactory.CreateDbContext())
        {
            (await assertContext.Folders.CountAsync()).Should().Be(0);
            (await assertContext.Artists.CountAsync()).Should().Be(0);
            (await assertContext.Songs.CountAsync()).Should().Be(0);
            (await assertContext.Albums.CountAsync()).Should().Be(0);
            (await assertContext.Genres.CountAsync()).Should().Be(0);
            (await assertContext.Playlists.CountAsync()).Should().Be(0);
            (await assertContext.PlaylistSongs.CountAsync()).Should().Be(0);
            (await assertContext.ListenHistory.CountAsync()).Should().Be(0);
            (await assertContext.SmartPlaylists.CountAsync()).Should().Be(0);
            (await assertContext.SmartPlaylistRules.CountAsync()).Should().Be(0);
        }

        _fileSystem.Received(1).DeleteDirectory(_pathConfig.AlbumArtCachePath, true);
        _fileSystem.Received(1).DeleteDirectory(_pathConfig.ArtistImageCachePath, true);
        _fileSystem.Received(1).DeleteDirectory(_pathConfig.LrcCachePath, true);
        _fileSystem.Received(1).DeleteDirectory(_pathConfig.PlaylistImageCachePath, true);
        _fileSystem.Received(1).CreateDirectory(_pathConfig.AlbumArtCachePath);
        _fileSystem.Received(1).CreateDirectory(_pathConfig.ArtistImageCachePath);
        _fileSystem.Received(1).CreateDirectory(_pathConfig.LrcCachePath);
        _fileSystem.Received(1).CreateDirectory(_pathConfig.PlaylistImageCachePath);
    }

    [Fact]
    public async Task ClearAllLibraryDataAsync_WhenAlbumArtIsLocked_StillClearsOtherLibraryContent()
    {
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
        _fileSystem.When(fs => fs.DeleteDirectory(_pathConfig.AlbumArtCachePath, true)).Do(_ => throw new IOException("Locked"));

        await _library.Reset.ClearAllLibraryDataAsync();

        _fileSystem.Received().DeleteDirectory(_pathConfig.LrcCachePath, true);
        _fileSystem.Received().CreateDirectory(_pathConfig.LrcCachePath);
    }

    [Fact]
    public async Task ClearAllLibraryDataAsync_WhenATableCannotBeCleared_RollsBackAndThrows()
    {
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(new Song { FilePath = @"C:\Music\song.mp3", Folder = new Folder { Name = "Music", Path = @"C:\Music" } });
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER KeepSongs BEFORE DELETE ON Songs BEGIN SELECT RAISE(ABORT, 'locked'); END;");
        }

        var reset = () => _library.Reset.ClearAllLibraryDataAsync();

        await reset.Should().ThrowAsync<SqliteException>();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(1);
        (await assertContext.Songs.CountAsync()).Should().Be(1);
        _fileSystem.DidNotReceive().DeleteDirectory(Arg.Any<string>(), Arg.Any<bool>());
    }
}
