using Microsoft.UI.Xaml.Controls;
using Nagi.Presentation.MusicServers;

namespace Nagi.WinUI.Dialogs;

public sealed partial class MusicServerDialog : ContentDialog
{
    public MusicServerDialog(MusicServerDialogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public MusicServerDialogViewModel ViewModel { get; }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = !await ViewModel.SubmitAsync();
        deferral.Complete();
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (ViewModel.IsBusy) args.Cancel = true;
    }
}
