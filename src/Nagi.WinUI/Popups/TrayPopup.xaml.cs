using Windows.Foundation;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Nagi.Presentation.Player;
using Nagi.Presentation.Theme;
using Nagi.WinUI.Helpers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT.Interop;

namespace Nagi.WinUI.Popups;

public sealed partial class TrayPopup : Window
{
    private readonly IThemeService _themeService;

    public TrayPopup(PlayerViewModel viewModel, IThemeService themeService)
    {
        ViewModel = viewModel;
        _themeService = themeService;
        InitializeComponent();

        // Set in code: a window's bindings start only when it activates, and the popup is measured as soon as it loads.
        Player.ViewModel = ViewModel;
        ApplyTheme();

        ConfigureWindowAppearance();

        AppWindow.Changed += OnAppWindowChanged;
        Activated += OnActivated;
        Closed += OnClosed;
        _themeService.ActualThemeChanged += ApplyTheme;
    }

    public PlayerViewModel ViewModel { get; }

    public event EventHandler? Deactivated;

    public void ShowPlayerView() => Player.ShowPlayer();

    private void ApplyTheme() =>
        OuterBorder.RequestedTheme = _themeService.IsLightTheme ? ElementTheme.Light : ElementTheme.Dark;

    public void SetWindowOpacity(byte alpha)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        PInvoke.SetLayeredWindowAttributes((HWND)hwnd, default, alpha, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
    }

    public void ShowInForeground()
    {
        AppWindow.Show();
        PInvoke.SetForegroundWindow((HWND)WindowNative.GetWindowHandle(this));
    }

    public async Task<double> ShowAndMeasureAsync(double targetWidthDips, CancellationToken token)
    {
        SetWindowOpacity(0);
        if (!OuterBorder.IsLoaded)
        {
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnLoaded(object sender, RoutedEventArgs args) => loaded.TrySetResult();

            OuterBorder.Loaded += OnLoaded;
            try
            {
                AppWindow.Show();
                await loaded.Task.WaitAsync(token);
            }
            finally
            {
                OuterBorder.Loaded -= OnLoaded;
            }
        }

        token.ThrowIfCancellationRequested();
        OuterBorder.Measure(new Size(targetWidthDips, double.PositiveInfinity));
        return OuterBorder.DesiredSize.Height;
    }

    private unsafe void ConfigureWindowAppearance()
    {
        var presenter = OverlappedPresenter.CreateForDialog();
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsResizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;

        var windowHandle = (HWND)WindowNative.GetWindowHandle(this);

        var exStyle = PInvoke.GetWindowLongPtr(windowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(windowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle | (nint)WINDOW_EX_STYLE.WS_EX_LAYERED);

        if (NativeMethods.IsWindows11OrNewer)
        {
            var preference = DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND;
            PInvoke.DwmSetWindowAttribute(windowHandle, DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE,
                &preference, sizeof(DWM_WINDOW_CORNER_PREFERENCE)).ThrowOnFailure();
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            Deactivated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidVisibilityChange) return;
        ViewModel.SetTrayPopupVisible(sender.IsVisible);
        if (!sender.IsVisible) Player.ShowPlayer();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppWindow.Changed -= OnAppWindowChanged;
        ViewModel.SetTrayPopupVisible(false);
        _themeService.ActualThemeChanged -= ApplyTheme;
    }
}
