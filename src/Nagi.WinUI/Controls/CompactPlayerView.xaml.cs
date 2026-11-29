using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nagi.Presentation.Player;
using Nagi.WinUI.Helpers;
using Nagi.WinUI.Styles;

namespace Nagi.WinUI.Controls;

/// <summary>
///     The small player shared by the mini player and the tray popup: the current song, the seek bar and the
///     transport buttons, or the songs up next. Each view switches between the two on its own.
/// </summary>
public sealed partial class CompactPlayerView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(PlayerViewModel), typeof(CompactPlayerView),
        new PropertyMetadata(null, (d, _) => ((CompactPlayerView)d).OnViewModelChanged()));

    public static readonly DependencyProperty HeaderTrailingContentProperty = DependencyProperty.Register(
        nameof(HeaderTrailingContent), typeof(object), typeof(CompactPlayerView), new PropertyMetadata(null));

    private bool _isQueueShown;
    private bool _isOnImage;

    public CompactPlayerView()
    {
        InitializeComponent();
        Loaded += (_, _) => VisualStateManager.GoToState(this, IsOnImage ? "OnImage" : "OnTheme", false);
        Unloaded += (_, _) => ShowPlayer();
    }

    public PlayerViewModel? ViewModel
    {
        get => (PlayerViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>
    ///     Light controls for showing the player over album art, as the mini player does. Set it in XAML: it has
    ///     no effect once the control has loaded.
    /// </summary>
    public bool IsOnImage
    {
        get => _isOnImage;
        set
        {
            _isOnImage = value;
            // The slider reads its colors when it applies its template, so they have to be in place before that.
            if (value)
                MediaSeekerSlider.Resources.MergedDictionaries.Add(
                    new ResourceDictionary { Source = new Uri(AppResourceKeys.MediaOnImageSeekerSliderColorsUri) });
        }
    }

    /// <summary>Shown at the end of the header row, such as the mini player's restore button.</summary>
    public object? HeaderTrailingContent
    {
        get => GetValue(HeaderTrailingContentProperty);
        set => SetValue(HeaderTrailingContentProperty, value);
    }

    /// <summary>The parts that take pointer input, for a host that drags its window by the rest.</summary>
    public FrameworkElement[] InteractiveElements =>
        [MediaSeekerSlider, MediaControlsPanel, BackButton, QueueListView, Artists];

    /// <summary>Raised after the view switched between the player and the queue.</summary>
    public event Action? ViewChanged;

    public void ShowPlayer()
    {
        SetQueueShown(false);
        GoToView("PlayerView");
    }

    private void ShowQueue()
    {
        SetQueueShown(true);
        GoToView("QueueView");
    }

    private void SetQueueShown(bool shown)
    {
        if (_isQueueShown == shown) return;
        _isQueueShown = shown;
        ViewModel!.SetCompactQueueShown(shown);
    }

    private void GoToView(string state)
    {
        VisualStateManager.GoToState(this, state, false);
        ViewChanged?.Invoke();
    }

    private void OnViewModelChanged()
    {
        if (ViewModel is not { } viewModel) return;
        PlayerInputHelper.AttachSeekSlider(MediaSeekerSlider, viewModel);
        Bindings.Update();
    }

    private void QueueButton_Click(object sender, RoutedEventArgs e) => ShowQueue();

    private void BackButton_Click(object sender, RoutedEventArgs e) => ShowPlayer();

    private void VolumeButton_PointerWheelChanged(object sender, PointerRoutedEventArgs e) =>
        PlayerInputHelper.StepVolumeWithWheel(sender, e, ViewModel!);
}
