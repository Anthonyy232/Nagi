using System.IO.MemoryMappedFiles;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;

namespace Nagi.Core.Playback;

public sealed class PlaybackStateStore(IPathConfiguration pathConfig, ILogger<PlaybackStateStore> logger)
    : IPlaybackStateStore
{
    public Task<PlaybackState?> LoadAsync() => Task.Run(Load);

    private PlaybackState? Load()
    {
        try
        {
            using var stream = File.OpenRead(pathConfig.PlaybackStateFilePath);
            return stream.Length is > 0 and <= int.MaxValue
                ? ReadMapped(stream)
                : JsonSerializer.Deserialize(stream, CoreJsonContext.Default.PlaybackState);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Discarding invalid playback state.");
            Clear();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Error reading playback state.");
            return null;
        }
    }

    private static unsafe PlaybackState? ReadMapped(FileStream stream)
    {
        var length = checked((int)stream.Length);
        using var file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        using var view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
        var handle = view.SafeMemoryMappedViewHandle;
        byte* pointer = null;
        handle.AcquirePointer(ref pointer);
        try
        {
            return JsonSerializer.Deserialize(new ReadOnlySpan<byte>(pointer, length), CoreJsonContext.Default.PlaybackState);
        }
        finally
        {
            handle.ReleasePointer();
        }
    }

    public async Task SaveAsync(PlaybackState state)
    {
        var path = pathConfig.PlaybackStateFilePath;
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, state, CoreJsonContext.Default.PlaybackState).ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not remove temporary playback state {Path}.", temporaryPath); }
            throw;
        }
    }

    public void Clear()
    {
        try
        {
            File.Delete(pathConfig.PlaybackStateFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Error clearing playback state file.");
        }
    }
}
