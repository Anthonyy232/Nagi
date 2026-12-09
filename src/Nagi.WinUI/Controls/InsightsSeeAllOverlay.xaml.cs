using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nagi.Presentation.Insights;

namespace Nagi.WinUI.Controls;

public sealed partial class InsightsSeeAllOverlay : UserControl
{
    public InsightsSeeAllOverlay(InsightsViewModel viewModel)
    {
        ViewModel = viewModel.SeeAll;
        InitializeComponent();
    }

    public InsightsSeeAllViewModel ViewModel { get; }

    private void OnBackdropTapped(object sender, TappedRoutedEventArgs e) => ViewModel.CloseCommand.Execute(null);

    private void OnPanelTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;
}
