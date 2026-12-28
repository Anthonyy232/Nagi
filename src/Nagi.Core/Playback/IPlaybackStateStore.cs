namespace Nagi.Core.Playback;

public interface IPlaybackStateStore
{
    Task<PlaybackState?> LoadAsync();

    Task SaveAsync(PlaybackState state);

    Task SavePositionAsync(PlaybackPosition position);

    void Clear();
}
