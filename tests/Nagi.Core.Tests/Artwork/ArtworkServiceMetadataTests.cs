using Nagi.Core.Model;
using System.Net;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Artwork;

public class ArtworkServiceMetadataTests : LibraryTestBase
{
    [Theory]
    [InlineData(ServiceProviderIds.LastFm)]
    [InlineData(ServiceProviderIds.TheAudioDb)]
    [InlineData(ServiceProviderIds.FanartTv)]
    [InlineData(ServiceProviderIds.MusicBrainz)]
    public async Task ArtistMetadata_TemporaryProviderFailure_RemainsRetryable(string providerId)
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist
        {
            Name = "Retry artist",
            MusicBrainzId = providerId == ServiceProviderIds.MusicBrainz ? null : Guid.NewGuid().ToString()
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, providerId);
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(
            ServiceResult<ArtistInfo>.FromTemporaryError(), ServiceResult<ArtistInfo>.FromSuccessNotFound());
        _theAudioDbService.GetArtistMetadataAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(
            ServiceResult<TheAudioDbArtistInfo>.FromTemporaryError(), ServiceResult<TheAudioDbArtistInfo>.FromSuccessNotFound());
        _fanartTvService.GetArtistImagesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            ServiceResult<FanartTvArtistImages>.FromTemporaryError(), ServiceResult<FanartTvArtistImages>.FromSuccessNotFound());
        _musicBrainzService.SearchArtistAsync(artist.Name, Arg.Any<CancellationToken>()).Returns(
            ServiceResult<string>.FromTemporaryError(), ServiceResult<string>.FromSuccessNotFound());

        var failed = await _library.Artwork.GetArtistDetailsAsync(artist.Id);
        failed!.MetadataLastCheckedUtc.Should().BeNull();

        var retried = await _library.Artwork.GetArtistDetailsAsync(artist.Id);
        retried!.MetadataLastCheckedUtc.Should().NotBeNull();
    }

    [Theory]
    [InlineData(ServiceProviderIds.MusicBrainz)]
    [InlineData(ServiceProviderIds.CoverArtArchive, ServiceProviderIds.AppleMusic)]
    public async Task ArtistMetadata_WithoutAnEnabledSourceThatCanLookTheArtistUp_MarksTheArtistChecked(
        params string[] providerIds)
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Name = "Known artist", MusicBrainzId = Guid.NewGuid().ToString() };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, providerIds);

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        result!.MetadataLastCheckedUtc.Should().NotBeNull();
        await _musicBrainzService.DidNotReceive().SearchArtistAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(ServiceProviderIds.TheAudioDb)]
    [InlineData(ServiceProviderIds.MusicBrainz)]
    public async Task ArtistMetadata_ProviderFailure_UsesLowerPriorityBiography(string providerId)
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist
        {
            Name = "Fallback artist",
            MusicBrainzId = providerId == ServiceProviderIds.MusicBrainz ? null : Guid.NewGuid().ToString()
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, providerId, ServiceProviderIds.LastFm);
        _theAudioDbService.GetArtistMetadataAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<TheAudioDbArtistInfo>.FromTemporaryError());
        _musicBrainzService.SearchArtistAsync(artist.Name, Arg.Any<CancellationToken>())
            .Returns(ServiceResult<string>.FromTemporaryError());
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo { Biography = "Fallback biography" }));

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        result!.Biography.Should().Be("Fallback biography");
        result.MetadataLastCheckedUtc.Should().BeNull();
    }

    [Fact]
    public async Task ArtistMetadata_FailedImageDownload_RetriesWithoutLosingBiography()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Name = "Image retry artist" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.LastFm);
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo
            {
                Biography = "Biography",
                ImageUrl = "https://example.com/artist.jpg"
            }));
        _httpMessageHandler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var failed = await _library.Artwork.GetArtistDetailsAsync(artist.Id);
        failed!.Biography.Should().Be("Biography");
        failed.LocalImageCachePath.Should().BeNull();
        failed.MetadataLastCheckedUtc.Should().BeNull();

        _httpMessageHandler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
        });
        _imageProcessor.ProcessImageBytesAsync(Arg.Any<byte[]>()).Returns(new byte[] { 4, 5, 6 });
        var retried = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        retried!.Biography.Should().Be("Biography");
        retried.LocalImageCachePath.Should().NotBeNullOrEmpty();
        retried.MetadataLastCheckedUtc.Should().NotBeNull();
        _fileSystem.Received(1).MoveFile(Arg.Is<string>(path => path.EndsWith(".tmp")), retried.LocalImageCachePath!, true);
        await _fileSystem.DidNotReceive().WriteAllBytesAsync(retried.LocalImageCachePath!, Arg.Any<byte[]>());
    }

    [Fact]
    public async Task ArtistMetadata_WithACustomImage_TakesTheBiographyAndLeavesTheImageAlone()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Id = Guid.NewGuid(), Name = "Custom image artist" };
        var customImage = Path.Combine(_pathConfig.ArtistImageCachePath, $"{artist.Id}.custom.jpg");
        artist.LocalImageCachePath = customImage;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.LastFm);
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo
            {
                Biography = "Biography",
                ImageUrl = "https://example.com/artist.jpg"
            }));

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        result!.Biography.Should().Be("Biography");
        result.LocalImageCachePath.Should().Be(customImage);
        _httpMessageHandler.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("dispose")]
    [InlineData("disable")]
    [InlineData("reset")]
    public async Task BackgroundMetadata_CancellationLetsActiveRunUnwind(string action)
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Name = "Pending artist" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.LastFm);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new TaskCompletionSource<ServiceResult<ArtistInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            started.TrySetResult(call.Arg<CancellationToken>());
            return provider.Task;
        });

        var run = _library.Artwork.StartMetadataBackgroundFetchAsync();
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task reset = Task.CompletedTask;
        if (action == "dispose") _library.Dispose();
        else if (action == "disable") _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, false);
        // The reset may finish at once: cancelling the run can unwind it, releasing the fetch, within that call.
        else reset = _library.Reset.ClearAllLibraryDataAsync();
        token.IsCancellationRequested.Should().BeTrue();
        provider.SetResult(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo { Biography = "Late result" }));
        await Task.WhenAll(run, reset).WaitAsync(TimeSpan.FromSeconds(5));

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var stored = await context.Artists.FindAsync(artist.Id);
            if (action == "reset") stored.Should().BeNull();
            else
            {
                stored!.Biography.Should().BeNull();
                stored.MetadataLastCheckedUtc.Should().BeNull();
            }
        }
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccessNotFound());
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        await _library.Artwork.StartMetadataBackgroundFetchAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await _lastFmService.Received(action == "disable" ? 2 : 1)
            .GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BackgroundMetadataFetch_AttemptsEachArtistOncePerRunAndRetriesOnNextRun()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.LastFm);
        _lastFmService.GetArtistInfoAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromTemporaryError());
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.AddRange(Enumerable.Range(0, 51).Select(i => new Artist { Name = $"Artist {i}" }));
            await context.SaveChangesAsync();
        }

        await _library.Artwork.StartMetadataBackgroundFetchAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await _lastFmService.Received(51).GetArtistInfoAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
            (await context.Artists.CountAsync(a => a.MetadataLastCheckedUtc == null)).Should().Be(51);

        _lastFmService.GetArtistInfoAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccessNotFound());
        await _library.Artwork.StartMetadataBackgroundFetchAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await _lastFmService.Received(102).GetArtistInfoAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Artists.CountAsync(a => a.MetadataLastCheckedUtc == null)).Should().Be(0);
    }

    [Fact]
    public async Task GetArtistDetailsAsync_WithMissingMetadataAndFetchAllowed_FetchesAndUpdatesArtist()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist
        { Id = Guid.NewGuid(), Name = "Remote Artist", Biography = null, LocalImageCachePath = null };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }

        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.LastFm);

        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo
            { Biography = "A cool bio.", ImageUrl = "http://example.com/image.jpg" }));

        var artistCachePath = _pathConfig.ArtistImageCachePath;
        var artistImageFilename = $"{artist.Id}.fetched.jpg";
        var expectedImagePath = Path.Combine(artistCachePath, artistImageFilename);
        _fileSystem.FileExists(expectedImagePath).Returns(false);
        _imageProcessor.ProcessImageBytesAsync(Arg.Any<byte[]>()).Returns(new byte[] { 4, 5, 6 });

        _httpMessageHandler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
        });

        var announced = new List<ArtistImageChange>();
        _library.Notifier.ArtistImagesChanged += (_, changes) => announced.AddRange(changes);

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        result.Should().NotBeNull();
        result!.Biography.Should().Be("A cool bio.");
        result.LocalImageCachePath.Should().Be(expectedImagePath);
        result.MetadataLastCheckedUtc.Should().NotBeNull();
        var change = announced.Should().ContainSingle().Subject;
        change.ArtistId.Should().Be(artist.Id);
        change.ImagePath.Should().Be(expectedImagePath);

        _fileSystem.Received(1).MoveFile(Arg.Is<string>(path => path.EndsWith(".tmp")), expectedImagePath, true);
    }

    [Fact]
    public async Task GetArtistDetailsAsync_WithOnlineMetadataOff_DoesNotCallRemoteServices()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, false);
        var artist = new Artist { Id = Guid.NewGuid(), Name = "Local Artist", Biography = null };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        result.Should().NotBeNull();
        result!.Biography.Should().BeNull();

        await _lastFmService.DidNotReceive().GetArtistInfoAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ArtistMetadata_WhenNoProvidersEnabled_DoesNotSetMetadataLastChecked()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Id = Guid.NewGuid(), Name = "Test Artist" };
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            context.SaveChanges();
        }

        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders);

        await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var assertArtist = await assertContext.Artists.FindAsync(artist.Id);
        assertArtist!.MetadataLastCheckedUtc.Should().BeNull();
    }

    [Fact]
    public async Task ArtistMetadata_OnlyCallsMbidDependentProvidersIfMbidIsAvailable()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Id = Guid.NewGuid(), Name = "Artist Without MBID", MusicBrainzId = null };
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            context.SaveChanges();
        }

        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.TheAudioDb, ServiceProviderIds.FanartTv,
            ServiceProviderIds.LastFm);
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo { Biography = "Available biography" }));

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);
        result!.Biography.Should().Be("Available biography");

        await _theAudioDbService.DidNotReceive().GetArtistMetadataAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _fanartTvService.DidNotReceive().GetArtistImagesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ArtistMetadata_UsesDeezerImageOverLastFmWhenNoMbidIsKnown()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        var artist = new Artist { Id = Guid.NewGuid(), Name = "Artist Without MBID" };
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(artist);
            context.SaveChanges();
        }

        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.FanartTv, ServiceProviderIds.Deezer,
            ServiceProviderIds.LastFm);
        _deezerService.GetArtistImageUrlAsync(artist.Name, Arg.Any<CancellationToken>())
            .Returns(ServiceResult<string>.FromSuccess("https://deezer.test/artist.jpg"));
        _lastFmService.GetArtistInfoAsync(artist.Name, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ArtistInfo>.FromSuccess(new ArtistInfo
            {
                Biography = "Last.fm biography",
                ImageUrl = "https://lastfm.test/artist.jpg"
            }));

        var result = await _library.Artwork.GetArtistDetailsAsync(artist.Id);

        result!.Biography.Should().Be("Last.fm biography");
        result.BiographySource.Should().Be(ServiceProviderIds.LastFm);
        _httpMessageHandler.Requests.Select(request => request.RequestUri!.AbsoluteUri)
            .Should().Equal("https://deezer.test/artist.jpg");
    }

    [Theory]
    [InlineData(ServiceResultStatus.Success, true, true)]
    [InlineData(ServiceResultStatus.Success, false, false)]
    [InlineData(ServiceResultStatus.SuccessNotFound, true, true)]
    [InlineData(ServiceResultStatus.TemporaryError, true, false)]
    public async Task MetadataBackgroundFetch_GivesAlbumsWithoutArtAnOnlineCover(ServiceResultStatus status, bool downloads,
        bool expectChecked)
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        const string coverPath = @"C:\cache\albumart\cover.light.dark.fetched.jpg";
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var album = new Album { Title = "Album" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = new Artist { Name = "Artist" }, Order = 0 });
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(
                new Song { Title = "One", FilePath = @"C:\Music\1.mp3", Folder = folder, Album = album, MusicBrainzReleaseId = "release-id" },
                new Song { Title = "Two", FilePath = @"C:\Music\2.mp3", Folder = folder, Album = album });
            context.SaveChanges();
        }

        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.CoverArtArchive);
        _albumCoverService.FindCoverUrlAsync(
                Arg.Is<AlbumCoverQuery>(q => q.Title == "Album" && q.ArtistName == "Artist" && q.ReleaseId == "release-id"),
                Arg.Any<CancellationToken>())
            .Returns(status switch
            {
                ServiceResultStatus.Success => ServiceResult<string>.FromSuccess("https://covers.test/front.jpg"),
                ServiceResultStatus.SuccessNotFound => ServiceResult<string>.FromSuccessNotFound(),
                _ => ServiceResult<string>.FromTemporaryError()
            });
        _httpMessageHandler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(
            downloads ? HttpStatusCode.OK : HttpStatusCode.NotFound)
        {
            Content = new ByteArrayContent([1, 2, 3])
        });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(Task.FromResult<(string?, string?, string?)>((coverPath, "light", "dark")));
        var changes = new List<LibraryChangeKind>();
        _library.Notifier.Changed += (_, e) => changes.Add(e.Kind);

        await _library.Artwork.StartMetadataBackgroundFetchAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var hasCover = status == ServiceResultStatus.Success && downloads;
        using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var storedAlbum = assertContext.Albums.Single();
        storedAlbum.CoverArtUri.Should().Be(hasCover ? coverPath : null);
        storedAlbum.CoverArtLastCheckedUtc.HasValue.Should().Be(expectChecked);
        assertContext.Songs.Select(s => new { s.AlbumArtUriFromTrack, s.DarkSwatchId }).ToList().Should().AllBeEquivalentTo(
            new { AlbumArtUriFromTrack = hasCover ? coverPath : null, DarkSwatchId = hasCover ? "dark" : null });
        changes.Should().Equal(hasCover ? [LibraryChangeKind.SongsChanged] : []);
    }

    [Fact]
    public async Task MetadataBackgroundFetch_KeepsArtThatAScanFoundDuringTheLookup()
    {
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, true);
        const string scannedCover = @"C:\cache\albumart\scanned.jpg";
        var album = new Album { Title = "Album" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = new Artist { Name = "Artist" }, Order = 0 });
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(new Song
            {
                Title = "One",
                FilePath = @"C:\Music\1.mp3",
                Folder = new Folder { Name = "Music", Path = @"C:\Music" },
                Album = album
            });
            context.SaveChanges();
        }

        _settingsService.EnableOnly(OnlineProviderSettings.MetadataProviders, ServiceProviderIds.CoverArtArchive);
        _albumCoverService.FindCoverUrlAsync(default!, default).ReturnsForAnyArgs(_ =>
        {
            using var scanContext = _dbHelper.ContextFactory.CreateDbContext();
            scanContext.Albums.Single().CoverArtUri = scannedCover;
            scanContext.SaveChanges();
            return ServiceResult<string>.FromSuccess("https://covers.test/front.jpg");
        });
        _httpMessageHandler.SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
        });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns(Task.FromResult<(string?, string?, string?)>((@"C:\cache\albumart\online.jpg", "light", "dark")));

        await _library.Artwork.StartMetadataBackgroundFetchAsync().WaitAsync(TimeSpan.FromSeconds(10));

        using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        assertContext.Albums.Single().CoverArtUri.Should().Be(scannedCover);
        assertContext.Albums.Single().CoverArtLastCheckedUtc.Should().NotBeNull();
        assertContext.Songs.Single().AlbumArtUriFromTrack.Should().BeNull();
    }

    [Fact]
    public async Task MetadataBackgroundFetch_DoesNothingWhileOnlineMetadataIsOff()
    {
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Artists.Add(new Artist { Name = "Artist" });
            context.Albums.Add(new Album { Title = "Album" });
            context.SaveChanges();
        }
        _settingsService.Set(OnlineProviderSettings.FetchOnlineMetadata, false);

        await _library.Artwork.StartMetadataBackgroundFetchAsync().WaitAsync(TimeSpan.FromSeconds(10));

        _lastFmService.ReceivedCalls().Should().BeEmpty();
        _albumCoverService.ReceivedCalls().Should().BeEmpty();
    }
}
