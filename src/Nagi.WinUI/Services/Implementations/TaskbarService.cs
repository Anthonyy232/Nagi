using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.Player;
using Nagi.Presentation.Resources;
using Nagi.WinUI.Styles;
using Windows.Foundation;
using Windows.UI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT.Interop;
using static Nagi.WinUI.Helpers.NativeMethods;
using static Windows.Win32.PInvoke;
using static Windows.Win32.UI.Shell.THUMBBUTTONFLAGS;
using static Windows.Win32.UI.Shell.THUMBBUTTONMASK;
using static Windows.Win32.UI.WindowsAndMessaging.WINDOW_LONG_PTR_INDEX;

namespace Nagi.WinUI.Services.Implementations;

public sealed class TaskbarService : IDisposable
{
    private const int PreviousButtonId = 1;
    private const int PlayPauseButtonId = 2;
    private const int NextButtonId = 3;
    private const int IconRefreshDebounceMs = 100;
    private const int DefaultIconSize = 16;
    private const string PreviousGlyphFluent = "\uF8AC";
    private const string PlayGlyphFluent = "\uF5B0";
    private const string PauseGlyphFluent = "\uF8AE";
    private const string NextGlyphFluent = "\uF8AD";

    private const string PreviousGlyphMdl2 = "\uE892";
    private const string PlayGlyphMdl2 = "\uE768";
    private const string PauseGlyphMdl2 = "\uE769";
    private const string NextGlyphMdl2 = "\uE893";
    private const string FluentIconFontFamily = "Segoe Fluent Icons";
    private const string Mdl2IconFontFamily = "Segoe MDL2 Assets";

    private readonly MainWindow _window;
    private readonly ILogger<TaskbarService> _logger;
    private readonly IMusicPlaybackService _playbackService;
    private readonly PlayerViewModel _player;
    private readonly IDispatcherService _dispatcherService;

    private readonly Lock _iconLock = new();

    private ITaskbarList4? _taskbarList;
    private HWND _windowHandle;
    private bool _isInitialized;
    private bool _isDisposed;
    private uint _wmTaskbarButtonCreated;

    private THUMBBUTTON[]? _buttons;
    private HICON _prevIcon;
    private HICON _nextIcon;
    private HICON _playIcon;
    private HICON _pauseIcon;

    private WNDPROC? _wndProcDelegate;
    private nint _oldWndProc;
    private long _accentColorCallbackToken;

    private readonly Debouncer _iconRefreshDebouncer = new(TimeSpan.FromMilliseconds(IconRefreshDebounceMs));

    public TaskbarService(
        MainWindow window,
        ILogger<TaskbarService> logger,
        IMusicPlaybackService playbackService,
        PlayerViewModel player,
        IDispatcherService dispatcherService)
    {
        _window = window;
        _logger = logger;
        _playbackService = playbackService;
        _player = player;
        _dispatcherService = dispatcherService;
    }

    private static SolidColorBrush AccentBrush => (SolidColorBrush)Application.Current.Resources[AppResourceKeys.AppPrimaryColorBrush];

    public void Start() => _window.Activated += OnWindowActivated;

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _window.Activated -= OnWindowActivated;
        if (_isDisposed) return;

        _windowHandle = (HWND)WindowNative.GetWindowHandle(_window);

        try
        {
            _taskbarList = (ITaskbarList4)new TaskbarList();
            Marshal.ThrowExceptionForHR(_taskbarList.HrInit());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize TaskbarList4");
            if (_taskbarList != null) Marshal.ReleaseComObject(_taskbarList);
            _taskbarList = null;
            return;
        }

        _wmTaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");

        _playbackService.PlaybackStateChanged += OnPlaybackChanged;
        _playbackService.TrackChanged += OnPlaybackChanged;
        _playbackService.QueueChanged += OnPlaybackChanged;
        _playbackService.ShuffleModeChanged += OnPlaybackChanged;
        _playbackService.RepeatModeChanged += OnPlaybackChanged;
        _accentColorCallbackToken = AccentBrush.RegisterPropertyChangedCallback(SolidColorBrush.ColorProperty,
            (_, _) => _ = RefreshIconsAsync());

        _wndProcDelegate = WndProc;
        _oldWndProc = SetWindowLongPtr(_windowHandle, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_wndProcDelegate));

        _isInitialized = true;
        _ = RefreshIconsAsync();
    }

    private LRESULT WndProc(HWND hWnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        HandleWindowMessage(msg, wParam);
        return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    private void HandleWindowMessage(uint msg, WPARAM wParam)
    {
        if (_isDisposed) return;

        if (msg == _wmTaskbarButtonCreated)
        {
            _logger.LogDebug("TaskbarButtonCreated received, reinitializing buttons");
            _buttons = null;
            _ = RefreshIconsAsync();
            return;
        }
        if (_taskbarList is null || msg != WM_COMMAND || (ushort)(wParam.Value >> 16) != THBN_CLICKED) return;

        var command = ((ushort)wParam.Value) switch
        {
            PreviousButtonId => _player.PreviousCommand,
            PlayPauseButtonId => _player.PlayPauseCommand,
            NextButtonId => _player.NextCommand,
            _ => null
        };
        if (command?.CanExecute(null) == true) command.Execute(null);
    }

    private Task RefreshIconsAsync()
    {
        if (!_isInitialized || _isDisposed) return Task.CompletedTask;

        return _iconRefreshDebouncer.RunAsync(async token =>
        {
            try
            {
                var foregroundColor = await _dispatcherService.EnqueueAsync(() =>
                    token.IsCancellationRequested || _isDisposed ? default : AccentBrush.Color).ConfigureAwait(false);

                await Task.Run(() =>
                {
                    if (!token.IsCancellationRequested && !_isDisposed)
                        GenerateIconsInternal(foregroundColor);
                }, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Failed to refresh taskbar icons");
            }
        });
    }

    private void OnPlaybackChanged()
    {
        if (_isDisposed) return;
        // The taskbar API needs the STA UI thread.
        _dispatcherService.TryEnqueue(UpdateTaskbarButtons);
    }

    private void GenerateIconsInternal(Color foreground)
    {
        if (_isDisposed) return;

        HICON newPrevIcon = default, newPlayIcon = default, newPauseIcon = default, newNextIcon = default;

        try
        {
            var iconSize = GetIconSizeForDpi();
            var isWin11 = IsWindows11OrNewer;
            var fontFamily = isWin11 ? FluentIconFontFamily : Mdl2IconFontFamily;
            var prevGlyph = isWin11 ? PreviousGlyphFluent : PreviousGlyphMdl2;
            var playGlyph = isWin11 ? PlayGlyphFluent : PlayGlyphMdl2;
            var pauseGlyph = isWin11 ? PauseGlyphFluent : PauseGlyphMdl2;
            var nextGlyph = isWin11 ? NextGlyphFluent : NextGlyphMdl2;

            newPrevIcon = RenderGlyphToIcon(prevGlyph, iconSize, foreground, fontFamily);
            newPlayIcon = RenderGlyphToIcon(playGlyph, iconSize, foreground, fontFamily);
            newPauseIcon = RenderGlyphToIcon(pauseGlyph, iconSize, foreground, fontFamily);
            newNextIcon = RenderGlyphToIcon(nextGlyph, iconSize, foreground, fontFamily);
            lock (_iconLock)
            {
                if (_isDisposed) return;

                var oldPrev = _prevIcon;
                var oldPlay = _playIcon;
                var oldPause = _pauseIcon;
                var oldNext = _nextIcon;

                _prevIcon = newPrevIcon;
                _playIcon = newPlayIcon;
                _pauseIcon = newPauseIcon;
                _nextIcon = newNextIcon;
                if (!oldPrev.IsNull) DestroyIcon(oldPrev);
                if (!oldPlay.IsNull) DestroyIcon(oldPlay);
                if (!oldPause.IsNull) DestroyIcon(oldPause);
                if (!oldNext.IsNull) DestroyIcon(oldNext);
                newPrevIcon = newPlayIcon = newPauseIcon = newNextIcon = default;
            }

            _dispatcherService.TryEnqueue(() =>
            {
                if (_isDisposed) return;

                if (_buttons == null)
                {
                    InitializeButtons();
                }
                else
                {
                    UpdateTaskbarButtons();
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate taskbar icons");
        }
        finally
        {
            if (!newPrevIcon.IsNull) DestroyIcon(newPrevIcon);
            if (!newPlayIcon.IsNull) DestroyIcon(newPlayIcon);
            if (!newPauseIcon.IsNull) DestroyIcon(newPauseIcon);
            if (!newNextIcon.IsNull) DestroyIcon(newNextIcon);
        }
    }

    private int GetIconSizeForDpi()
    {
        var scale = GetDpiScale(_windowHandle);
        return Math.Max(DefaultIconSize, (int)(DefaultIconSize * scale));
    }

    private HICON RenderGlyphToIcon(string glyph, int size, Color foreground, string fontFamily)
    {
        try
        {
            var device = CanvasDevice.GetSharedDevice();
            using var renderTarget = new CanvasRenderTarget(device, size, size, 96f);
            using var textFormat = new CanvasTextFormat
            {
                FontFamily = fontFamily,
                FontSize = size,
                HorizontalAlignment = CanvasHorizontalAlignment.Center,
                VerticalAlignment = CanvasVerticalAlignment.Center
            };
            using (var ds = renderTarget.CreateDrawingSession())
            {
                ds.Clear(Color.FromArgb(0, 0, 0, 0));
                ds.DrawText(glyph, new Rect(0, 0, size, size), foreground, textFormat);
            }

            var pixels = renderTarget.GetPixelBytes();
            return CreateIconFromPixels(pixels, size, size);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            _logger.LogError(ex, "Win2D rendering failed for glyph {Glyph}", glyph);
            return default;
        }
    }

    private unsafe HICON CreateIconFromPixels(byte[] pixels, int width, int height)
    {
        // A DIB section keeps the alpha.
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                biHeight = -height, // Negative for top-down DIB
                biPlanes = 1,
                biBitCount = 32
            }
        };

        void* bits;
        var color = CreateDIBSection(default, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        if (color.IsNull)
        {
            _logger.LogError("CreateDIBSection failed with error code: {ErrorCode}", Marshal.GetLastWin32Error());
            return default;
        }

        HBITMAP mask = default;
        try
        {
            Marshal.Copy(pixels, 0, (nint)bits, pixels.Length);
            // Windows requires a valid mask even when it uses the alpha channel.
            var maskBits = new byte[((width + 31) / 32) * 4 * height];
            fixed (byte* data = maskBits) mask = CreateBitmap(width, height, 1, 1, data);
            if (mask.IsNull)
            {
                _logger.LogError("CreateBitmap for mask failed with error code: {ErrorCode}", Marshal.GetLastWin32Error());
                return default;
            }

            var info = new ICONINFO { fIcon = true, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(&info);
        }
        finally
        {
            if (!mask.IsNull) DeleteObject(mask);
            DeleteObject(color);
        }
    }

    private static ReadOnlySpan<char> Tooltip(string text) => text.AsSpan(0, Math.Min(text.Length, 259));

    private void InitializeButtons()
    {
        if (_taskbarList == null) return;

        lock (_iconLock)
        {
            _buttons =
            [
                new THUMBBUTTON
                {
                    iId = PreviousButtonId,
                    dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS,
                    hIcon = _prevIcon,
                    szTip = Tooltip(Strings.Player_PreviousButton_ToolTip),
                    dwFlags = _playbackService.CanGoPrevious ? THBF_ENABLED : THBF_DISABLED
                },
                new THUMBBUTTON
                {
                    iId = PlayPauseButtonId,
                    dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS,
                    hIcon = _playbackService.IsPlaying ? _pauseIcon : _playIcon,
                    szTip = Tooltip(_playbackService.IsPlaying ? Strings.Tooltip_Pause : Strings.Generic_Play),
                    dwFlags = THBF_ENABLED
                },
                new THUMBBUTTON
                {
                    iId = NextButtonId,
                    dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS,
                    hIcon = _nextIcon,
                    szTip = Tooltip(Strings.Player_NextButton_ToolTip),
                    dwFlags = _playbackService.CanGoNext ? THBF_ENABLED : THBF_DISABLED
                }
            ];
            int hResult = _taskbarList.ThumbBarAddButtons(_windowHandle, _buttons);
            if (hResult < 0)
            {
                _logger.LogError("Failed to add thumbnail buttons: HRESULT 0x{HResult:X}", hResult);
            }
        }
    }

    private void UpdateTaskbarButtons()
    {
        if (_taskbarList == null || _buttons == null || _isDisposed) return;

        lock (_iconLock)
        {
            _buttons[0].hIcon = _prevIcon;
            _buttons[0].dwFlags = _playbackService.CanGoPrevious ? THBF_ENABLED : THBF_DISABLED;
            if (_playbackService.IsPlaying)
            {
                _buttons[1].hIcon = _pauseIcon;
                _buttons[1].szTip = Tooltip(Strings.Tooltip_Pause);
            }
            else
            {
                _buttons[1].hIcon = _playIcon;
                _buttons[1].szTip = Tooltip(Strings.Generic_Play);
            }
            _buttons[1].dwFlags = THBF_ENABLED;
            _buttons[2].hIcon = _nextIcon;
            _buttons[2].dwFlags = _playbackService.CanGoNext ? THBF_ENABLED : THBF_DISABLED;
            int hResult = _taskbarList.ThumbBarUpdateButtons(_windowHandle, _buttons);
            if (hResult < 0)
            {
                _logger.LogError("Failed to update thumbnail buttons: HRESULT 0x{HResult:X}", hResult);
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _window.Activated -= OnWindowActivated;
        if (_isInitialized)
        {
            // Put the window's own procedure back before the delegate it calls can be collected.
            SetWindowLongPtr(_windowHandle, GWLP_WNDPROC, _oldWndProc);
            _wndProcDelegate = null;
            AccentBrush.UnregisterPropertyChangedCallback(SolidColorBrush.ColorProperty, _accentColorCallbackToken);
            _playbackService.PlaybackStateChanged -= OnPlaybackChanged;
            _playbackService.TrackChanged -= OnPlaybackChanged;
            _playbackService.QueueChanged -= OnPlaybackChanged;
            _playbackService.ShuffleModeChanged -= OnPlaybackChanged;
            _playbackService.RepeatModeChanged -= OnPlaybackChanged;
        }

        _iconRefreshDebouncer.Dispose();
        lock (_iconLock)
        {
            if (!_prevIcon.IsNull) { DestroyIcon(_prevIcon); _prevIcon = default; }
            if (!_nextIcon.IsNull) { DestroyIcon(_nextIcon); _nextIcon = default; }
            if (!_playIcon.IsNull) { DestroyIcon(_playIcon); _playIcon = default; }
            if (!_pauseIcon.IsNull) { DestroyIcon(_pauseIcon); _pauseIcon = default; }
        }
        if (_taskbarList != null)
        {
            try
            {
                Marshal.ReleaseComObject(_taskbarList);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error releasing ITaskbarList4 COM object");
            }
            _taskbarList = null;
        }
    }
}
