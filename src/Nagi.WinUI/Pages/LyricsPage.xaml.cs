using System.ComponentModel;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Nagi.Core.Lyrics;
using Nagi.Presentation.Lyrics;
using Nagi.Presentation.Player;
using Nagi.WinUI.Helpers;

namespace Nagi.WinUI.Pages;

public sealed partial class LyricsPage : ViewModelPage
{
    private const double ScrollIntoViewRatio = 0.30;
    private const int AnimationDurationMs = 300;
    private const float ActiveScale = 1.03f;
    private const float InactiveScale = 1.0f;

    private const int InfluenceRadius = 6;

    private const string BaseLayerName = "BaseLayer";
    private const string ActiveLayerName = "ActiveLayer";
    private const string HoverBackgroundName = "HoverBackground";
    private readonly Storyboard _progressBarStoryboard = new();
    private readonly DoubleAnimation _progressBarAnimation = new() { To = 1 };
    private readonly SolidColorBrush _unsungWordBrush = new(Colors.Transparent);
    private readonly DispatcherQueueTimer _nextWordTimer;
    private readonly DispatcherQueueTimer _alignAfterJump;
    private bool _isUnloaded;

    private int _lastActiveOverlayIndex = -1;
    private int _alignmentAttempt;

    public LyricsPage()
    {
        ViewModel = GetViewModel<LyricsPageViewModel>();
        Player = GetViewModel<PlayerViewModel>();
        InitializeComponent();
        Storyboard.SetTarget(_progressBarAnimation, LineProgressScale);
        Storyboard.SetTargetProperty(_progressBarAnimation, nameof(ScaleTransform.ScaleX));
        _progressBarStoryboard.Children.Add(_progressBarAnimation);
        _nextWordTimer = DispatcherQueue.CreateTimer();
        _nextWordTimer.IsRepeating = false;
        _nextWordTimer.Tick += OnNextWordTimerTick;
        _alignAfterJump = DispatcherQueue.CreateTimer();
        _alignAfterJump.Interval = TimeSpan.FromMilliseconds(60);
        _alignAfterJump.IsRepeating = false;
        _alignAfterJump.Tick += OnAlignmentTimerTick;

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.LyricsScrollRequested += OnLyricsScrollRequested;
        Unloaded += OnPageUnloaded;
    }

    public LyricsPageViewModel ViewModel { get; }

    public PlayerViewModel Player { get; }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SystemVisualSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
        Player.PropertyChanged += OnPlayerPropertyChanged;
        UpdateFullScreenState();
        if (Resources["PageLoadStoryboard"] is Storyboard storyboard)
        {
            storyboard.Begin();
            if (!SystemVisualSettings.AnimationsEnabled) storyboard.SkipToFill();
        }
        UpdateCurrentLineProgress();

        if (ViewModel.HasLyrics) OnLyricsScrollRequested(disableAnimation: true);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        SystemVisualSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
        Player.PropertyChanged -= OnPlayerPropertyChanged;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.LyricsScrollRequested -= OnLyricsScrollRequested;
        Unloaded -= OnPageUnloaded;
        Bindings.StopTracking();
        _progressBarStoryboard.Stop();
        _nextWordTimer.Tick -= OnNextWordTimerTick;
        _alignAfterJump.Tick -= OnAlignmentTimerTick;
        _nextWordTimer.Stop();
        _alignAfterJump.Stop();
    }

    private void OnNextWordTimerTick(DispatcherQueueTimer sender, object args) => UpdateSungWords();

    private void OnAlignmentTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (!IsLoaded || !ViewModel.IsFollowingPosition) return;
        ScrollToCurrentLine(disableAnimation: true, attempt: _alignmentAttempt);
    }

    private void OnAnimationsEnabledChanged(bool isEnabled)
    {
        ApplyAllLineVisuals();
        ScrollToCurrentLine(disableAnimation: true);
        UpdateCurrentLineProgress();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.ShowNoLyricsMessage):
                UpdateFullScreenState();
                break;

            case nameof(ViewModel.IsFollowingPosition):
                if (!ViewModel.IsFollowingPosition)
                {
                    _progressBarStoryboard.Stop();
                    _nextWordTimer.Stop();
                    _alignAfterJump.Stop();
                }
                break;

            case nameof(ViewModel.IsPlaying):
            case nameof(ViewModel.CurrentPosition):
            case nameof(ViewModel.SongDuration):
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_isUnloaded) return;
                    UpdateCurrentLineProgress();
                });
                break;
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Player.IsFullScreen)) UpdateFullScreenState();
    }

    private void FullScreenArtworkArea_SizeChanged(object sender, SizeChangedEventArgs e) =>
        FullScreenArtwork.Size = Math.Min(e.NewSize.Width, e.NewSize.Height);

    private void UpdateFullScreenState() => VisualStateManager.GoToState(this,
        !Player.IsFullScreen ? "Windowed" : ViewModel.ShowNoLyricsMessage ? "FullScreenWithoutLyrics" : "FullScreen",
        false);

    private void OnLyricsScrollRequested(bool disableAnimation)
    {
        if (!IsLoaded) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || !ViewModel.IsFollowingPosition) return;
            if (disableAnimation)
            {
                LyricsScrollViewer.UpdateLayout();
                ApplyAllLineVisuals();
            }
            else AnimateLineTransition();
            ScrollToCurrentLine(disableAnimation);
            UpdateCurrentLineProgress();
        });
    }

    private void LyricsRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not Grid grid) return;

        ApplyLineVisual(grid, args.Index, ViewModel.CurrentLineIndex, false);
        if (args.Index == ViewModel.CurrentLineIndex && ViewModel.CurrentLine is { Words.Count: > 0 })
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UpdateSungWords);
    }

    private void LyricsRepeater_ElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is not Grid grid) return;

        var text = (TextBlock)Layer(grid, ActiveLayerName).Children[0];
        if (text.Inlines.Count > 1) text.Inlines.Clear();
        SetHoverVisible(grid, false);
    }

    private void ScrollToCurrentLine(bool disableAnimation, int attempt = 0)
    {
        _alignAfterJump.Stop();
        var lineIndex = ViewModel.CurrentLineIndex;
        if (lineIndex < 0)
        {
            LyricsScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }

        if (LyricsRepeater.ItemsSourceView is not { } source || lineIndex >= source.Count) return;
        var element = LyricsRepeater.TryGetElement(lineIndex);
        if (element is null)
        {
            element = LyricsRepeater.GetOrCreateElement(lineIndex);
            LyricsRepeater.UpdateLayout();
            element.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = false,
                VerticalAlignmentRatio = ScrollIntoViewRatio,
                VerticalOffset = element.ActualSize.Y * ScrollIntoViewRatio
            });
        }
        else
        {
            var target = Math.Clamp(GetLineOffset(element), 0, LyricsScrollViewer.ScrollableHeight);
            if (Math.Abs(target - LyricsScrollViewer.VerticalOffset) <= 1) return;

            LyricsScrollViewer.ChangeView(null, target, null, disableAnimation || !SystemVisualSettings.AnimationsEnabled);
            if (attempt == 0) return;
        }

        if (attempt < 5)
        {
            _alignmentAttempt = attempt + 1;
            _alignAfterJump.Start();
        }
    }

    private double GetLineOffset(UIElement line)
    {
        var middle = line.ActualSize.Y / 2;
        var offset = line.TransformToVisual(LyricsRepeater).TransformPoint(new(0, middle)).Y - middle;
        return offset < 0 ? line.ActualOffset.Y : offset;
    }

    private void LyricsScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var viewportHeight = e.NewSize.Height;
        TopSpacer.Height = viewportHeight * ScrollIntoViewRatio;
        BottomSpacer.Height = viewportHeight * (1.0 - ScrollIntoViewRatio);

        if (e.PreviousSize.Height <= 0 || ViewModel.CurrentLineIndex < 0 ||
            LyricsRepeater.TryGetElement(ViewModel.CurrentLineIndex) is not { } line) return;

        if (Math.Abs(GetLineOffset(line) - LyricsScrollViewer.VerticalOffset) < line.ActualSize.Y / 2)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (IsLoaded && ViewModel.IsFollowingPosition) ScrollToCurrentLine(disableAnimation: true);
            });
    }

    private void AnimateLineTransition()
    {
        var currentIndex = ViewModel.CurrentLineIndex;
        var previousIndex = _lastActiveOverlayIndex;
        if (previousIndex < 0 && currentIndex < 0) return;

        var first = previousIndex < 0 ? currentIndex
            : currentIndex < 0 ? previousIndex
            : Math.Min(previousIndex, currentIndex);
        var last = Math.Max(previousIndex, currentIndex);

        UpdateLinesInRange(
            Math.Max(0, first - InfluenceRadius),
            Math.Min(ViewModel.LyricLines.Count - 1, last + InfluenceRadius),
            currentIndex, true);

        _lastActiveOverlayIndex = currentIndex;
    }

    private void ApplyAllLineVisuals()
    {
        var currentIndex = ViewModel.CurrentLineIndex;

        UpdateLinesInRange(0, ViewModel.LyricLines.Count - 1, currentIndex, false);

        _lastActiveOverlayIndex = currentIndex;
    }

    private void UpdateLinesInRange(int minIndex, int maxIndex, int currentIndex, bool animate)
    {
        var count = VisualTreeHelper.GetChildrenCount(LyricsRepeater);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(LyricsRepeater, i) is not Grid grid) continue;
            var index = LyricsRepeater.GetElementIndex(grid);
            if (index >= minIndex && index <= maxIndex)
                ApplyLineVisual(grid, index, currentIndex, animate);
        }
    }

    private static void ApplyLineVisual(Grid grid, int index, int currentIndex, bool animate)
    {
        var distance = currentIndex >= 0 ? Math.Abs(index - currentIndex) : 0;
        var isActive = index == currentIndex;
        SetLayerOpacity(Layer(grid, BaseLayerName), (float)GetOpacityForDistance(distance), animate);
        SetLayerOpacity(Layer(grid, ActiveLayerName), isActive ? 1.0f : 0.0f, animate);
        var scale = isActive ? ActiveScale : InactiveScale;
        if (animate)
            CompositionAnimationHelper.AnimateScale(grid, scale, AnimationDurationMs);
        else
        {
            var visual = ElementCompositionPreview.GetElementVisual(grid);
            visual.StopAnimation("Scale");
            visual.Scale = new Vector3(scale, scale, 1);
        }
    }

    private static void SetLayerOpacity(Panel layer, float opacity, bool animate)
    {
        // Opacity on each TextBlock preserves ClearType; fading the panel rasterizes its children.
        foreach (var element in layer.Children)
        {
            if (animate) CompositionAnimationHelper.AnimateOpacity(element, opacity, AnimationDurationMs);
            else CompositionAnimationHelper.SetOpacityImmediate(element, opacity);
        }
    }

    private static double GetOpacityForDistance(int distance)
    {
        return Math.Max(0.05, Math.Pow(0.55, distance));
    }

    private void LyricItem_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var visual = ElementCompositionPreview.GetElementVisual((UIElement)sender);
        visual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
    }

    private void LyricItem_PointerEntered(object sender, PointerRoutedEventArgs e) => SetHoverVisible(sender, true);

    private void LyricItem_PointerExited(object sender, PointerRoutedEventArgs e) => SetHoverVisible(sender, false);

    private static void SetHoverVisible(object sender, bool visible)
    {
        if (sender is Grid grid)
            ((UIElement)grid.FindName(HoverBackgroundName)).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Panel Layer(Grid line, string name) => (Panel)line.FindName(name);

    private async void LyricItem_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is Grid grid && grid.Tag is LyricLine clickedLine)
        {
            await ViewModel.SeekToLineAsync(clickedLine);
        }
    }

    private void UpdateCurrentLineProgress()
    {
        if (!ViewModel.IsFollowingPosition) return;
        UpdateSungWords();
        _progressBarStoryboard.Stop();

        var (fraction, remaining) = ViewModel.GetCurrentLineProgress();
        LyricsProgressBar.Value = fraction * 100;
        LineProgressScale.ScaleX = fraction;
        if (!ViewModel.IsPlaying || remaining <= TimeSpan.Zero || !SystemVisualSettings.AnimationsEnabled) return;

        _progressBarAnimation.Duration = remaining;
        _progressBarStoryboard.Begin();
    }

    private void UpdateSungWords()
    {
        _nextWordTimer.Stop();
        if (!IsLoaded || !ViewModel.IsFollowingPosition || ViewModel.CurrentLine is not { Words.Count: > 0 } line ||
            LyricsRepeater.TryGetElement(ViewModel.CurrentLineIndex) is not Grid grid) return;

        var (sungLength, nextWordIn) = ViewModel.GetCurrentLineSungText();

        var text = (TextBlock)Layer(grid, ActiveLayerName).Children[0];
        if (text.Inlines is not [Run sung, Run] || sung.Text.Length != sungLength)
        {
            text.Inlines.Clear();
            text.Inlines.Add(new Run { Text = line.Text[..sungLength] });
            text.Inlines.Add(new Run { Text = line.Text[sungLength..], Foreground = _unsungWordBrush });
        }

        if (!ViewModel.IsPlaying || nextWordIn is not { } delay) return;
        _nextWordTimer.Interval = delay;
        _nextWordTimer.Start();
    }
}
