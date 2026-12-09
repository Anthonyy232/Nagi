using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public interface ISystemMediaControls
{
    event Action? PlayPressed;
    event Action? PausePressed;
    event Action? NextPressed;
    event Action? PreviousPressed;

    event Action<TimeSpan>? SeekRequested;

    void SetNavigationEnabled(bool canGoNext, bool canGoPrevious);

    void SetPlaybackStatus(SystemMediaPlaybackStatus status);

    void SetTimeline(TimeSpan position, TimeSpan duration);

    Task SetNowPlayingAsync(Song song);

    void Clear();
}
