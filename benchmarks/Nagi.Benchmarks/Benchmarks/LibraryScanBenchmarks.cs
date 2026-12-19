using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Nagi.Benchmarks.Helpers;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class LibraryScanBenchmarks : IDisposable
{
    private LibraryBenchmarkFixture _fixture = null!;
    private Guid _folderId;

    [Params(100, 500, 10_000)]
    public int SongCount;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture();
        _fixture.CreateDatabase();
        var library = Path.Combine(_fixture.RootPath, "Library");
        SyntheticAudioGenerator.GenerateLibrary(library, SongCount);
        _folderId = (await _fixture.Folders.AddFolderAsync(library))!.Id;
        await _fixture.Folders.RescanFolderForMusicAsync(_folderId);
        VerifyScan();
    }

    [GlobalCleanup]
    public void Dispose() => _fixture.Dispose();

    [IterationSetup(Target = nameof(InitialScan))]
    public void ResetLibrary()
    {
        using var context = _fixture.ContextFactory.CreateDbContext();
        context.Songs.ExecuteDelete();
        context.Albums.ExecuteDelete();
        context.Artists.ExecuteDelete();
    }

    [IterationCleanup]
    public void VerifyScan()
    {
        using var context = _fixture.ContextFactory.CreateDbContext();
        var indexedCount = context.Songs.Count();
        var invalidCount = context.Songs.Count(song => song.DurationTicks <= 0 || !song.Title.StartsWith("Benchmark Track "));
        if (indexedCount != SongCount || invalidCount != 0)
            throw new InvalidOperationException($"Indexed {indexedCount}/{SongCount} songs, with {invalidCount} invalid durations or titles.");
    }

    [Benchmark]
    public Task InitialScan() => _fixture.Folders.RescanFolderForMusicAsync(_folderId);

    [Benchmark]
    public Task RescanNoChanges() => _fixture.Folders.RescanFolderForMusicAsync(_folderId);
}
