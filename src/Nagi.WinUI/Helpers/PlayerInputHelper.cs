using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nagi.Presentation.Player;
using Windows.System;

namespace Nagi.WinUI.Helpers;

internal static class PlayerInputHelper
{
    public static bool HasKeyboardFocus(FrameworkElement player) =>
        player.XamlRoot is { } root &&
        FocusManager.GetFocusedElement(root) is UIElement { FocusState: FocusState.Keyboard } focused &&
        focused.FindAscendant<FrameworkElement>(ancestor => ancestor == player) is not null;

    public static void AttachSeekSlider(Slider slider, PlayerViewModel viewModel)
    {
        // Slider marks its own pointer events handled, so plain += handlers would never see a drag start or end.
        slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => viewModel.IsUserDraggingSlider = true), true);
        slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => viewModel.IsUserDraggingSlider = false), true);
        slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => viewModel.IsUserDraggingSlider = false), true);
        var seekingWithKeyboard = false;
        slider.PreviewKeyDown += (_, e) =>
        {
            if (!IsSeekKey(e.Key)) return;
            seekingWithKeyboard = true;
            viewModel.IsUserDraggingSlider = true;
        };
        slider.PreviewKeyUp += (_, e) =>
        {
            if (IsSeekKey(e.Key)) FinishKeyboardSeek();
        };
        slider.LostFocus += (_, _) => FinishKeyboardSeek();

        void FinishKeyboardSeek()
        {
            if (!seekingWithKeyboard) return;
            seekingWithKeyboard = false;
            viewModel.IsUserDraggingSlider = false;
        }
    }

    public static void StepVolumeWithWheel(object sender, PointerRoutedEventArgs e, PlayerViewModel viewModel)
    {
        var delta = e.GetCurrentPoint((UIElement)sender).Properties.MouseWheelDelta;
        if (delta != 0) viewModel.StepVolume(delta > 0);
        e.Handled = true;
    }

    private static bool IsSeekKey(VirtualKey key) =>
        key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
            or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End;
}
