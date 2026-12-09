using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nagi.Presentation.Player;
using Nagi.WinUI.Helpers;
using Nagi.WinUI.Styles;

namespace Nagi.WinUI.Controls;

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

    public object? HeaderTrailingContent
    {
        get => GetValue(HeaderTrailingContentProperty);
        set => SetValue(HeaderTrailingContentProperty, value);
    }

    public FrameworkElement[] InteractiveElements =>
        [MediaSeekerSlider, MediaControlsPanel, BackButton, QueueListView, Artists];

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
