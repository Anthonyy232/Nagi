using H.NotifyIcon;
using H.NotifyIcon.EfficiencyMode;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Shell;
using Nagi.WinUI.Controls;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT.Interop;

namespace Nagi.WinUI.Services.Implementations;

public sealed class WindowService : IWindowService, IDisposable
{
    private readonly MainWindow _mainWindow;
    private readonly AppWindow _appWindow;
    private readonly Func<MiniPlayerWindow> _createMiniPlayerWindow;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<WindowService> _logger;
    private readonly WindowEfficiencyMode _efficiencyMode;
    private MiniPlayerWindow? _miniPlayerWindow;
    private bool _isDisposed;
    private OverlappedPresenterState? _lastPresenterState;

    public WindowService(MainWindow mainWindow, Func<MiniPlayerWindow> createMiniPlayerWindow,
        IMusicPlaybackService playbackService, IDispatcherService dispatcherService, ILogger<WindowService> logger)
    {
        _mainWindow = mainWindow;
        _appWindow = mainWindow.AppWindow;
        _lastPresenterState = PresenterState;
        _createMiniPlayerWindow = createMiniPlayerWindow;
        _dispatcherService = dispatcherService;
        _logger = logger;
        _efficiencyMode = new WindowEfficiencyMode(this, playbackService, dispatcherService, enabled =>
        {
            _logger.LogDebug("Setting efficiency mode to: {IsEnabled}", enabled);
            EfficiencyModeUtilities.SetEfficiencyMode(enabled);
        });

        _appWindow.Closing += OnAppWindowClosing;
        _mainWindow.Closed += OnWindowClosed;
        _appWindow.Changed += OnAppWindowChanged;
    }

    public event Action<WindowClosingEventArgs>? Closing;

    public event Action? Minimized;

    public event Action? UIStateChanged;

    public bool IsVisible => _appWindow.IsVisible;

    public bool IsMiniPlayerActive => _miniPlayerWindow is not null;

    private OverlappedPresenterState? PresenterState => (_appWindow.Presenter as OverlappedPresenter)?.State;

    public bool IsMinimized => PresenterState == OverlappedPresenterState.Minimized;

    public bool IsFullScreen => _mainWindow.IsFullScreen;

    public void SetFullScreen(bool isFullScreen)
    {
        // Playback stopping at shutdown leaves full screen; a closed window's presenter change hangs the exit.
        if (!IsExiting) _mainWindow.SetFullScreen(isFullScreen);
    }

    public bool IsExiting { get; private set; }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _logger.LogDebug("Disposing and cleaning up resources.");

        _efficiencyMode.Dispose();

        _appWindow.Closing -= OnAppWindowClosing;
        _mainWindow.Closed -= OnWindowClosed;
        _appWindow.Changed -= OnAppWindowChanged;
        _appWindow.IsShownInSwitchers = true;

        var miniPlayer = _miniPlayerWindow;
        _miniPlayerWindow = null;
        if (miniPlayer is not null)
        {
            miniPlayer.RestoreRequested -= ShowAndActivate;
            miniPlayer.Closed -= OnMiniPlayerClosed;
            _dispatcherService.TryEnqueue(() =>
            {
                try
                {
                    miniPlayer.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not close the mini player during shutdown.");
                }
            });
        }
    }

    public void Hide()
    {
        if (IsVisible) _mainWindow.Hide(false);
        _efficiencyMode.Update();
    }

    public void ShowAndActivate()
    {
        _efficiencyMode.SetEnabled(false);

        var windowHandle = (HWND)WindowNative.GetWindowHandle(_mainWindow);
        if (windowHandle == PInvoke.GetForegroundWindow() && IsVisible && !IsMinimized && !IsMiniPlayerActive)
        {
            _logger.LogDebug("Window is already foreground and active, skipping redundant activation.");
            return;
        }

        HideMiniPlayer();
        _appWindow.IsShownInSwitchers = true;
        BringToForeground(windowHandle);
    }

    public void ShowMinimized()
    {
        _appWindow.Show(false);
        ((FrameworkElement)_mainWindow.Content).UpdateLayout();
        ((OverlappedPresenter)_appWindow.Presenter).Minimize(false);
    }

    public void ShowMiniPlayer()
    {
        if (_miniPlayerWindow is not null) return;

        _dispatcherService.TryEnqueue(() =>
        {
            if (_isDisposed || _miniPlayerWindow is not null) return;

            try
            {
                _miniPlayerWindow = _createMiniPlayerWindow();
                _miniPlayerWindow.RestoreRequested += ShowAndActivate;
                _miniPlayerWindow.Closed += OnMiniPlayerClosed;
                _miniPlayerWindow.Activate();
                _appWindow.IsShownInSwitchers = false;

                UIStateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "Failed to show Mini Player.");
                ShowAndActivate();
            }
        });
    }

    public void Exit()
    {
        IsExiting = true;
        _dispatcherService.TryEnqueue(_mainWindow.Close);
    }

    // Windows only lets the foreground process take the foreground, so borrow its input thread while activating.
    private void BringToForeground(HWND windowHandle)
    {
        var foregroundThreadId = PInvoke.GetWindowThreadProcessId(PInvoke.GetForegroundWindow());
        var currentThreadId = PInvoke.GetCurrentThreadId();
        var attached = foregroundThreadId != 0 && foregroundThreadId != currentThreadId &&
                       PInvoke.AttachThreadInput(foregroundThreadId, currentThreadId, true);
        try
        {
            PInvoke.BringWindowToTop(windowHandle);
            // SW_RESTORE also un-maximizes, so only use it to bring the window back from minimized.
            if (IsMinimized) PInvoke.ShowWindow(windowHandle, SHOW_WINDOW_CMD.SW_RESTORE);
            _appWindow.Show();
            PInvoke.SetForegroundWindow(windowHandle);
        }
        finally
        {
            if (attached) PInvoke.AttachThreadInput(foregroundThreadId, currentThreadId, false);
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        var closing = new WindowClosingEventArgs();
        Closing?.Invoke(closing);
        if (closing.Cancel) args.Cancel = true;
        else IsExiting = true;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args) => IsExiting = true;

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidVisibilityChange && !args.DidPresenterChange && !args.DidSizeChange) return;

        var state = PresenterState;
        if (_lastPresenterState != state)
        {
            _lastPresenterState = state;
            switch (state)
            {
                case OverlappedPresenterState.Minimized:
                    Minimized?.Invoke();
                    break;

                case OverlappedPresenterState.Restored:
                    _appWindow.IsShownInSwitchers = true;
                    HideMiniPlayer();
                    break;
            }
        }
        else if (!args.DidVisibilityChange && !args.DidPresenterChange) return;

        UIStateChanged?.Invoke();
    }

    private void HideMiniPlayer()
    {
        _dispatcherService.TryEnqueue(() =>
        {
            if (_isDisposed || _miniPlayerWindow is null) return;

            try
            {
                _miniPlayerWindow.Close();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception while hiding Mini Player.");
                _miniPlayerWindow = null;
            }
        });
    }

    private void OnMiniPlayerClosed(object? sender, WindowEventArgs args)
    {
        var miniPlayer = (MiniPlayerWindow)sender!;
        miniPlayer.RestoreRequested -= ShowAndActivate;
        miniPlayer.Closed -= OnMiniPlayerClosed;
        _miniPlayerWindow = null;

        if (!IsExiting && (!IsVisible || IsMinimized)) ShowAndActivate();

        UIStateChanged?.Invoke();
    }
}
