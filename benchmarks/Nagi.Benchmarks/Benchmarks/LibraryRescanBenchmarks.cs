using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.Platform;
using NSubstitute;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class LibraryRescanBenchmarks : IDisposable
{
    private const int SongCount = 100_000;
    private const int LyricsCount = 10_000;
    private readonly IFileSystemService _files = Substitute.For<IFileSystemService>();
    private LibraryBenchmarkFixture _fixture = null!;
    private Guid _folderId;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture(_files);
        await _fixture.CreateQueryLibraryAsync(SongCount);
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        var folder = await context.Folders.SingleAsync();
        _folderId = folder.Id;
        var modified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(321);
        await context.Songs.ExecuteUpdateAsync(update => update.SetProperty(song => song.FileModifiedDate, modified));
        var paths = await context.Songs.Select(song => song.FilePath).ToListAsync();
        var files = paths.Select(path => (path, modified)).ToList();
        files.AddRange(paths.Take(LyricsCount).Select(path => (Path.ChangeExtension(path, ".lrc"), modified)));
        _files.ListFolder(folder.Path).Returns(new FolderListing(files, []));
        _files.DirectoryExists(folder.Path).Returns(true);

        if (!await DiscoverLyrics() || await Rescan() ||
            await context.Songs.CountAsync(song => song.LrcFilePath != null) != LyricsCount ||
            await context.Songs.CountAsync() != SongCount)
            throw new InvalidOperationException("Scanning the listing did not preserve the library and attach the expected lyrics.");
    }

    [GlobalCleanup]
    public void Dispose() => _fixture.Dispose();

    [IterationSetup(Target = nameof(DiscoverLyrics))]
    public void ClearLyrics()
    {
        using var context = _fixture.ContextFactory.CreateDbContext();
        context.Songs.Where(song => song.LrcFilePath != null)
            .ExecuteUpdate(update => update.SetProperty(song => song.LrcFilePath, (string?)null));
        _files.ClearReceivedCalls();
    }

    [Benchmark]
    public Task<bool> DiscoverLyrics() => _fixture.Folders.RescanFolderForMusicAsync(_folderId);

    [Benchmark]
    public Task<bool> Rescan() => _fixture.Folders.RescanFolderForMusicAsync(_folderId);
}
