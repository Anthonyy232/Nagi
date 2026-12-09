using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Nagi.WinUI.Helpers;

namespace Nagi.WinUI.Controls;

public sealed partial class NowPlayingIndicator : UserControl
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive),
        typeof(bool),
        typeof(NowPlayingIndicator),
        new PropertyMetadata(false, OnPlaybackStateChanged));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying),
        typeof(bool),
        typeof(NowPlayingIndicator),
        new PropertyMetadata(true, OnPlaybackStateChanged));

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public NowPlayingIndicator()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SystemVisualSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
        ApplyState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        SystemVisualSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
        EqualizerStoryboard.Stop();
    }

    private void OnAnimationsEnabledChanged(bool isEnabled) => ApplyState();

    private static void OnPlaybackStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((NowPlayingIndicator)d).ApplyState();
    }

    private void ApplyState()
    {
        if (!IsLoaded) return;

        if (!IsActive)
        {
            RootGrid.Visibility = Visibility.Collapsed;
            EqualizerStoryboard.Stop();
            return;
        }

        RootGrid.Visibility = Visibility.Visible;
        if (!SystemVisualSettings.AnimationsEnabled)
        {
            EqualizerStoryboard.Stop();
        }
        else if (IsPlaying)
        {
            if (EqualizerStoryboard.GetCurrentState() == ClockState.Stopped)
                EqualizerStoryboard.Begin();
            else
                EqualizerStoryboard.Resume();
        }
        else
        {
            EqualizerStoryboard.Pause();
        }
    }
}
