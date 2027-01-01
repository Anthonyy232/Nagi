using Windows.Foundation;
using Windows.Graphics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nagi.Presentation.Player;
using Nagi.WinUI.Helpers;

namespace Nagi.WinUI.Controls;

public sealed partial class MiniPlayerView : UserControl
{
    private readonly Window _parentWindow;
    private readonly FrameworkElement[] _interactiveElements;
    private bool _isUnloaded;
    private bool _isDeactivated;
    private bool _isPointerOverPlayer;

    public MiniPlayerView(Window parentWindow, PlayerViewModel viewModel)
    {
        InitializeComponent();
        _parentWindow = parentWindow;
        ViewModel = viewModel;
        _interactiveElements = [.. Player.InteractiveElements, RestoreButton];

        HoverDetector.PointerEntered += OnPointerEntered;
        HoverDetector.PointerExited += OnPointerExited;
        HoverDetector.PointerCanceled += OnPointerExited;
        HoverControlsContainer.GotFocus += OnPlayerFocusChanged;
        HoverControlsContainer.LostFocus += OnPlayerFocusChanged;

        foreach (var element in _interactiveElements) element.SizeChanged += OnInteractiveRegionChanged;
        SizeChanged += OnInteractiveRegionChanged;
        Player.ViewChanged += () => DispatcherQueue.TryEnqueue(UpdateInteractiveRegions);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public PlayerViewModel ViewModel { get; }

    public UIElement TitleBarDragRegion => DragHandle;

    public event EventHandler? RestoreButtonClicked;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = false;
        _parentWindow.Activated += OnWindowActivated;

        UpdateHoverControls(useTransitions: false);

        UpdateInteractiveRegions();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        _parentWindow.Activated -= OnWindowActivated;
    }

    private void OnInteractiveRegionChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateInteractiveRegions();
    }

    private void UpdateInteractiveRegions()
    {
        if (_isUnloaded) return;
        if (XamlRoot is null) return;

        try
        {
            var scale = XamlRoot.RasterizationScale;
            var rects = new List<RectInt32>();
            foreach (var element in _interactiveElements) AddRectIfVisible(rects, element, scale);

            var windowId = _parentWindow.AppWindow.Id;
            var nonClientSource = InputNonClientPointerSource.GetForWindowId(windowId);
            nonClientSource.SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch
        {
        }
    }

    private void AddRectIfVisible(List<RectInt32> rects, FrameworkElement element, double scale)
    {
        if (element.Visibility != Visibility.Visible) return;
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return;

        var bounds = element.TransformToVisual(this).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        var left = (int)Math.Floor(bounds.Left * scale);
        var top = (int)Math.Floor(bounds.Top * scale);
        rects.Add(new RectInt32(left, top,
            (int)Math.Ceiling(bounds.Right * scale) - left,
            (int)Math.Ceiling(bounds.Bottom * scale) - top));
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_isUnloaded) return;

        _isDeactivated = args.WindowActivationState == WindowActivationState.Deactivated;
        if (_isDeactivated) _isPointerOverPlayer = false;
        UpdateHoverControls(useTransitions: false);
    }

    private void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreButtonClicked?.Invoke(this, EventArgs.Empty);
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverPlayer = true;
        UpdateHoverControls();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverPlayer = false;
        UpdateHoverControls();
    }

    private void OnPlayerFocusChanged(object sender, RoutedEventArgs e) => UpdateHoverControls(useTransitions: false);

    private void UpdateHoverControls(bool useTransitions = true)
    {
        if (_isUnloaded) return;
        var visible = _isPointerOverPlayer || (!_isDeactivated && PlayerInputHelper.HasKeyboardFocus(HoverControlsContainer));
        var targetOpacity = visible ? 1f : 0f;

        if (useTransitions)
        {
            CompositionAnimationHelper.AnimateOpacity(HoverControlsContainer, targetOpacity, 200);
        }
        else
        {
            CompositionAnimationHelper.SetOpacityImmediate(HoverControlsContainer, targetOpacity);
        }
    }
}
