using Windows.Graphics;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Nagi.Core.Platform;
using Nagi.Presentation.Shell;
using Nagi.WinUI.Helpers;
using Nagi.WinUI.Popups;
using WinRT.Interop;

namespace Nagi.WinUI.Services.Implementations;

public class TrayPopupService : ITrayPopupService, IDisposable
{
    private const int VERTICAL_OFFSET = 24;
    private const int DEACTIVATION_DEBOUNCE_MS = 200;
    private const int POPUP_WIDTH_DIPS = 384;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<TrayPopupService> _logger;
    private readonly Func<TrayPopup> _createPopup;

    private CancellationTokenSource? _transition;
    private bool _isDisposed;
    private long _lastDeactivatedTime;
    private TrayPopup? _popupWindow;

    public TrayPopupService(Func<TrayPopup> createPopup,
        IDispatcherService dispatcherService, ILogger<TrayPopupService> logger)
    {
        _createPopup = createPopup;
        _dispatcherService = dispatcherService;
        _logger = logger;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _logger.LogDebug("Disposing TrayPopupService.");

        CancelTransition();

        if (_popupWindow is not null)
        {
            _popupWindow.Deactivated -= OnPopupDeactivated;
            _popupWindow.Closed -= OnPopupWindowClosed;
        }

        var popup = _popupWindow;
        _popupWindow = null;

        if (popup != null)
        {
            _dispatcherService.TryEnqueue(() => popup.Close());
        }

        _isDisposed = true;
    }

    public void TogglePopup()
    {
        if (_isDisposed)
        {
            _logger.LogWarning("TogglePopup called on a disposed service.");
            return;
        }

        if (_transition is not null || Environment.TickCount64 - _lastDeactivatedTime < DEACTIVATION_DEBOUNCE_MS)
        {
            _logger.LogDebug("Popup toggle debounced (Animating: {IsAnimating}, Time since deactivation: {Time}ms)",
                _transition is not null, Environment.TickCount64 - _lastDeactivatedTime);
            return;
        }

        if (_popupWindow == null) CreateWindow();

        var popup = _popupWindow!;
        _ = TransitionAsync(popup, !popup.AppWindow.IsVisible);
    }

    public void HidePopup()
    {
        if (_popupWindow is not { } popup) return;
        if (_transition is not null)
        {
            CancelTransition();
            popup.AppWindow.Hide();
            popup.SetWindowOpacity(255);
        }
        else if (popup.AppWindow.IsVisible) _ = TransitionAsync(popup, false);
    }

    private void CancelTransition()
    {
        var transition = _transition;
        _transition = null;
        transition?.Cancel();
    }

    private async Task TransitionAsync(TrayPopup popup, bool show)
    {
        using var transition = new CancellationTokenSource();
        _transition = transition;
        try
        {
            RectInt32? bounds = show ? await MeasurePopupAsync(popup, transition.Token) : null;
            await TrayPopupAnimation.AnimateAsync(popup, bounds, transition.Token);
        }
        catch (OperationCanceledException) when (transition.IsCancellationRequested)
        {
            _logger.LogDebug("Tray popup transition cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to change tray popup visibility.");
            if (_transition == transition) popup.AppWindow.Hide();
        }
        finally
        {
            if (_transition == transition) _transition = null;
        }
    }

    private async Task<RectInt32> MeasurePopupAsync(TrayPopup popup, CancellationToken token)
    {
        popup.ShowPlayerView();

        var windowHandle = WindowNative.GetWindowHandle(popup);
        var scale = NativeMethods.GetDpiScale(windowHandle);

        var contentHeight = await popup.ShowAndMeasureAsync(POPUP_WIDTH_DIPS, token);
        token.ThrowIfCancellationRequested();

        popup.AppWindow.ResizeClient(new SizeInt32(
            (int)Math.Ceiling(POPUP_WIDTH_DIPS * scale),
            (int)Math.Ceiling(contentHeight * scale)));
        var finalWidth = popup.AppWindow.Size.Width;
        var finalHeight = popup.AppWindow.Size.Height;

        var cursorPosition = NativeMethods.GetCursorPosition();
        var workArea = DisplayArea.GetFromPoint(cursorPosition, DisplayAreaFallback.Nearest).WorkArea;

        var finalX = cursorPosition.X - finalWidth / 2;
        finalX = Math.Max(workArea.X, Math.Min(workArea.X + workArea.Width - finalWidth, finalX));

        var finalY = cursorPosition.Y - finalHeight - VERTICAL_OFFSET;
        if (finalY < workArea.Y) finalY = cursorPosition.Y + VERTICAL_OFFSET;

        var finalRect = new RectInt32(finalX, finalY, finalWidth, finalHeight);
        _logger.LogDebug("Calculated popup position: {PopupRect}", finalRect);

        return finalRect;
    }

    private void CreateWindow()
    {
        _logger.LogDebug("Creating the tray popup window.");
        _popupWindow = _createPopup();
        _popupWindow.Deactivated += OnPopupDeactivated;
        _popupWindow.Closed += OnPopupWindowClosed;
    }

    private void OnPopupDeactivated(object? sender, EventArgs e)
    {
        _lastDeactivatedTime = Environment.TickCount64;
        _logger.LogDebug("Popup deactivated. Hiding.");
        HidePopup();
    }

    private void OnPopupWindowClosed(object? sender, WindowEventArgs args)
    {
        if (sender is TrayPopup popup)
        {
            _logger.LogDebug("Tray popup window closed. Cleaning up references.");
            popup.Deactivated -= OnPopupDeactivated;
            popup.Closed -= OnPopupWindowClosed;
            CancelTransition();
            _popupWindow = null;
        }
    }
}
