using System.IO.MemoryMappedFiles;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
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
            var state = stream.Length is > 0 and <= int.MaxValue
                ? ReadMapped(stream)
                : JsonSerializer.Deserialize(stream, CoreJsonContext.Default.PlaybackState);
            if (state != null && state.QueueId != Guid.Empty && ReadPosition() is { } position && position.QueueId == state.QueueId)
            {
                state.PositionId = position.PositionId;
                state.IsLoaded = position.IsLoaded;
                state.Elapsed = position.Elapsed;
            }
            return state;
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

    private PlaybackPosition? ReadPosition()
    {
        try
        {
            using var stream = File.OpenRead(pathConfig.PlaybackPositionFilePath);
            return JsonSerializer.Deserialize(stream, CoreJsonContext.Default.PlaybackPosition);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read the latest playback position.");
            return null;
        }
    }

    public Task SaveAsync(PlaybackState state) =>
        Task.Run(() => WriteAsync(pathConfig.PlaybackStateFilePath, state, CoreJsonContext.Default.PlaybackState));

    public Task SavePositionAsync(PlaybackPosition position) =>
        WriteAsync(pathConfig.PlaybackPositionFilePath, position, CoreJsonContext.Default.PlaybackPosition);

    private async Task WriteAsync<T>(string path, T value, JsonTypeInfo<T> type)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, value, type).ConfigureAwait(false);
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
        Delete(pathConfig.PlaybackStateFilePath);
        Delete(pathConfig.PlaybackPositionFilePath);
    }

    private void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Error clearing playback file {Path}.", path);
        }
    }
}
