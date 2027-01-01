using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public class ReplayGainServiceTests
{
    [Fact]
    public async Task CancellationDuringAnalysis_PropagatesStopsFurtherSongsAndLetsALaterScanRun()
    {
        using var database = new DbContextFactoryTestHelper();
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            var folder = new Folder { Path = "C:\\Music" };
            context.Songs.AddRange(
                new Song { FilePath = "C:\\Music\\one.mp3", Folder = folder },
                new Song { FilePath = "C:\\Music\\two.mp3", Folder = folder });
            await context.SaveChangesAsync();
        }

        using var cancellation = new CancellationTokenSource();
        var analyzer = Substitute.For<ILoudnessAnalyzer>();
        analyzer.AnalyzeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<(double LoudnessLufs, double Peak)?>(cancellation.Token);
        });
        var metadata = Substitute.For<IMetadataService>();
        metadata.WriteReplayGain(Arg.Any<string>(), null, 0, 0.5).Returns(new ReplayGainWrite(0, 0.5));
        var service = new ReplayGainService(database.ContextFactory, analyzer, metadata, new LibraryNotifier(),
            NullLogger<ReplayGainService>.Instance);

        Func<Task> analyze = () => service.ScanLibraryAsync(cancellationToken: cancellation.Token);

        await analyze.Should().ThrowAsync<OperationCanceledException>();
        await analyzer.Received(1).AnalyzeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await using (var saved = database.ContextFactory.CreateDbContext())
            (await saved.Songs.CountAsync(song => song.ReplayGainTrackGain != null)).Should().Be(0);

        analyzer.AnalyzeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((-18.0, 0.5));
        await service.ScanLibraryAsync();

        await using var rescanned = database.ContextFactory.CreateDbContext();
        (await rescanned.Songs.CountAsync(song => song.ReplayGainTrackGain != null)).Should().Be(2);
    }

    [Fact]
    public async Task CancellationDuringTagWrite_PreservesCompletedGainOnTheNextScan()
    {
        const string filePath = @"C:\Music\one.mp3";
        using var database = new DbContextFactoryTestHelper();
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(new Song { FilePath = filePath, Folder = new Folder { Path = @"C:\Music" } });
            await context.SaveChangesAsync();
        }

        using var cancellation = new CancellationTokenSource();
        var analyzer = Substitute.For<ILoudnessAnalyzer>();
        analyzer.AnalyzeAsync(filePath, Arg.Any<CancellationToken>()).Returns((-15, 0.75));
        var metadata = Substitute.For<IMetadataService>();
        metadata.WriteReplayGain(filePath, null, -3, 0.75).Returns(_ =>
        {
            cancellation.Cancel();
            return new ReplayGainWrite(-3, 0.75);
        });
        var service = new ReplayGainService(database.ContextFactory, analyzer, metadata, new LibraryNotifier(),
            NullLogger<ReplayGainService>.Instance);

        Func<Task> scan = () => service.ScanLibraryAsync(cancellationToken: cancellation.Token);
        await scan.Should().ThrowAsync<OperationCanceledException>();
        await service.ScanLibraryAsync();

        await analyzer.Received(1).AnalyzeAsync(filePath, Arg.Any<CancellationToken>());
        await using var saved = database.ContextFactory.CreateDbContext();
        var song = await saved.Songs.SingleAsync();
        song.ReplayGainTrackGain.Should().Be(-3);
        song.ReplayGainTrackPeak.Should().Be(0.75);
    }

    [Fact]
    public async Task ScanLibraryAsync_DuringAPass_ReturnsAtOnceAndThePassRunsOneMoreRound()
    {
        using var database = new DbContextFactoryTestHelper();
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(new Song { FilePath = "C:\\Music\\one.mp3", Folder = new Folder { Path = "C:\\Music" } });
            await context.SaveChangesAsync();
        }

        var firstAnalysisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstAnalysis = new TaskCompletionSource<(double LoudnessLufs, double Peak)?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var analyses = 0;
        var analyzer = Substitute.For<ILoudnessAnalyzer>();
        analyzer.AnalyzeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (Interlocked.Increment(ref analyses) > 1) return Task.FromResult<(double LoudnessLufs, double Peak)?>(null);
            firstAnalysisStarted.SetResult();
            return releaseFirstAnalysis.Task;
        });
        var service = new ReplayGainService(database.ContextFactory, analyzer, Substitute.For<IMetadataService>(), new LibraryNotifier(),
            NullLogger<ReplayGainService>.Instance);

        var firstPass = service.ScanLibraryAsync();
        await firstAnalysisStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await service.ScanLibraryAsync().WaitAsync(TimeSpan.FromSeconds(5));
        analyses.Should().Be(1);

        releaseFirstAnalysis.SetResult(null);
        await firstPass.WaitAsync(TimeSpan.FromSeconds(5));
        analyses.Should().Be(2);
    }

    [Fact]
    public async Task ScanLibraryAsync_LeavesServerSongsOut()
    {
        using var database = new DbContextFactoryTestHelper();
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(
                new Song { FilePath = "C:\\Music\\one.mp3", Folder = new Folder { Path = "C:\\Music" } },
                new Song { FilePath = "nagi-server:0123\\s1", RemoteId = "s1", Folder = new Folder { Path = "nagi-server:0123" } });
            await context.SaveChangesAsync();
        }
        var analyzer = Substitute.For<ILoudnessAnalyzer>();
        analyzer.AnalyzeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(double LoudnessLufs, double Peak)?>(null));
        var service = new ReplayGainService(database.ContextFactory, analyzer, Substitute.For<IMetadataService>(), new LibraryNotifier(),
            NullLogger<ReplayGainService>.Instance);

        await service.ScanLibraryAsync();

        await analyzer.Received(1).AnalyzeAsync("C:\\Music\\one.mp3", Arg.Any<CancellationToken>());
        await analyzer.DidNotReceive().AnalyzeAsync("nagi-server:0123\\s1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScanLibraryAsync_DoesNotOverwriteANewerImportWhileSavingTheBatch()
    {
        const string path = @"C:\Music\one.mp3";
        var original = DateTime.UtcNow.AddDays(-1);
        var edited = original.AddMinutes(2);
        using var database = new DbContextFactoryTestHelper();
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(new Song
            {
                FilePath = path,
                Folder = new Folder { Path = @"C:\Music" },
                FileModifiedDate = original
            });
            await context.SaveChangesAsync();
        }

        var analyzer = Substitute.For<ILoudnessAnalyzer>();
        analyzer.AnalyzeAsync(path, Arg.Any<CancellationToken>()).Returns((-14, 0.5));
        var metadata = Substitute.For<IMetadataService>();
        metadata.WriteReplayGain(path, original, -4, 0.5).Returns(_ =>
        {
            using var editor = database.ContextFactory.CreateDbContext();
            var song = editor.Songs.Single();
            song.FileModifiedDate = edited;
            song.Tags = """{"MOOD":"Live"}""";
            editor.SaveChanges();
            return new ReplayGainWrite(-4, 0.5, original.AddMinutes(1));
        });
        var service = new ReplayGainService(database.ContextFactory, analyzer, metadata, new LibraryNotifier(),
            NullLogger<ReplayGainService>.Instance);

        await service.ScanLibraryAsync();

        await using var saved = database.ContextFactory.CreateDbContext();
        var current = await saved.Songs.SingleAsync();
        current.FileModifiedDate.Should().Be(edited);
        current.Tags.Should().Be("""{"MOOD":"Live"}""");
        current.ReplayGainTrackGain.Should().BeNull();
    }

    [Fact]
    public async Task ScanLibraryAsync_WhenTagWriteFails_KeepsCalculatedGainAndOriginalFileMetadata()
    {
        var original = DateTime.UtcNow.AddDays(-1);
        using var database = new DbContextFactoryTestHelper();
        await using (var context = database.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(new Song
            {
                FilePath = @"C:\Music\one.mp3",
                Folder = new Folder { Path = @"C:\Music" },
                FileModifiedDate = original,
                Tags = """{"MOOD":"Calm"}"""
            });
            await context.SaveChangesAsync();
        }
        var analyzer = Substitute.For<ILoudnessAnalyzer>();
        analyzer.AnalyzeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(double LoudnessLufs, double Peak)?>((-14, 0.5)));
        var metadata = Substitute.For<IMetadataService>();
        metadata.WriteReplayGain(@"C:\Music\one.mp3", original, -4, 0.5).Returns(new ReplayGainWrite(-4, 0.5));
        var service = new ReplayGainService(database.ContextFactory, analyzer, metadata, new LibraryNotifier(),
            NullLogger<ReplayGainService>.Instance);

        await service.ScanLibraryAsync();

        await using var saved = database.ContextFactory.CreateDbContext();
        var song = await saved.Songs.SingleAsync();
        song.ReplayGainTrackGain.Should().Be(-4);
        song.FileModifiedDate.Should().Be(original);
        song.Tags.Should().Be("""{"MOOD":"Calm"}""");
        metadata.Received(1).WriteReplayGain(@"C:\Music\one.mp3", original, -4, 0.5);
    }
}
