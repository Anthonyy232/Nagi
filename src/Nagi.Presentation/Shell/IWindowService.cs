namespace Nagi.Presentation.Shell;

public interface IWindowService
{
    bool IsVisible { get; }

    bool IsMiniPlayerActive { get; }

    bool IsMinimized { get; }

    bool IsFullScreen { get; }

    bool IsExiting { get; }

    event Action<WindowClosingEventArgs>? Closing;

    event Action? Minimized;

    event Action? UIStateChanged;

    void Hide();

    void ShowAndActivate();

    void ShowMinimized();

    void ShowMiniPlayer();

    void Exit();

    void SetEfficiencyMode(bool isEnabled);

    void SetFullScreen(bool isFullScreen);
}

public sealed class WindowClosingEventArgs : EventArgs
{
    public bool Cancel { get; set; }
}
