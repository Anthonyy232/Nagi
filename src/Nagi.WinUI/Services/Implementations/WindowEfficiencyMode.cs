using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Shell;

namespace Nagi.WinUI.Services.Implementations;

internal sealed class WindowEfficiencyMode : IDisposable
{
    private readonly IWindowService _window;
    private readonly IMusicPlaybackService _playback;
    private readonly IDispatcherService _dispatcher;
    private readonly Action<bool> _apply;
    private bool? _enabled;
    private bool _disposed;

    internal WindowEfficiencyMode(IWindowService window, IMusicPlaybackService playback, IDispatcherService dispatcher,
        Action<bool> apply)
    {
        _window = window;
        _playback = playback;
        _dispatcher = dispatcher;
        _apply = apply;
        window.UIStateChanged += Update;
        playback.PlaybackStateChanged += OnPlaybackStateChanged;
    }

    private void OnPlaybackStateChanged()
    {
        if (_dispatcher.HasThreadAccess) Update();
        else _dispatcher.TryEnqueue(Update);
    }

    internal void Update()
    {
        if (_disposed || _window.IsExiting) return;
        var background = !_window.IsVisible || _window.IsMiniPlayerActive || _window.IsMinimized;
        SetEnabled(background && !_playback.IsPlaying);
    }

    internal void SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return;
        _apply(enabled);
        _enabled = enabled;
    }

    public void Dispose()
    {
        _disposed = true;
        _window.UIStateChanged -= Update;
        _playback.PlaybackStateChanged -= OnPlaybackStateChanged;
        SetEnabled(false);
    }
}
