using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nagi.Presentation.Shell;

namespace Nagi.WinUI.Controls;

public sealed partial class OnboardingLibraryPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(OnboardingViewModel),
        typeof(OnboardingLibraryPanel),
        new PropertyMetadata(null));

    public OnboardingLibraryPanel()
    {
        InitializeComponent();
    }

    public OnboardingViewModel? ViewModel
    {
        get => (OnboardingViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
}
