using System.Diagnostics;
using Windows.Graphics;
using Microsoft.UI.Xaml.Media;
using Nagi.WinUI.Helpers;
using Nagi.WinUI.Popups;

namespace Nagi.WinUI.Services.Implementations;

internal static class TrayPopupAnimation
{
    private const float StartScale = 0.85f;

    public static async Task AnimateAsync(TrayPopup window, RectInt32? showRect, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (window.AppWindow is null || (showRect is null && !window.AppWindow.IsVisible)) return;
        var showing = showRect.HasValue;
        var fullRect = showRect ?? new RectInt32(window.AppWindow.Position.X, window.AppWindow.Position.Y,
            window.AppWindow.Size.Width, window.AppWindow.Size.Height);
        if (!SystemVisualSettings.AnimationsEnabled)
        {
            window.SetWindowOpacity(255);
            if (showing)
            {
                window.AppWindow.MoveAndResize(fullRect);
                window.ShowInForeground();
            }
            else window.AppWindow.Hide();
            return;
        }
        var scaledWidth = (int)(fullRect.Width * StartScale);
        var scaledHeight = (int)(fullRect.Height * StartScale);
        var scaledRect = new RectInt32(fullRect.X + (fullRect.Width - scaledWidth) / 2,
            fullRect.Y + (fullRect.Height - scaledHeight) / 2, scaledWidth, scaledHeight);
        var startRect = showing ? scaledRect : fullRect;
        var endRect = showing ? fullRect : scaledRect;
        var durationMs = showing ? 250f : 200f;

        if (showing)
        {
            window.SetWindowOpacity(0);
            window.AppWindow.MoveAndResize(startRect);
            window.ShowInForeground();
        }

        var stopwatch = Stopwatch.StartNew();
        while (SystemVisualSettings.AnimationsEnabled && stopwatch.Elapsed.TotalMilliseconds < durationMs)
        {
            token.ThrowIfCancellationRequested();
            var progress = Math.Clamp((float)stopwatch.Elapsed.TotalMilliseconds / durationMs, 0f, 1f);
            var eased = showing ? 1 - MathF.Pow(1 - progress, 3) : progress * progress * progress;
            window.AppWindow.MoveAndResize(new RectInt32(
                (int)float.Lerp(startRect.X, endRect.X, eased),
                (int)float.Lerp(startRect.Y, endRect.Y, eased),
                (int)float.Lerp(startRect.Width, endRect.Width, eased),
                (int)float.Lerp(startRect.Height, endRect.Height, eased)));
            window.SetWindowOpacity((byte)(255 * (showing ? eased : 1 - eased)));
            await YieldToRendering(token);
        }

        token.ThrowIfCancellationRequested();
        if (showing) window.AppWindow.MoveAndResize(endRect);
        else window.AppWindow.Hide();
        window.SetWindowOpacity(255);
    }

    private static async Task YieldToRendering(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, object args) => tcs.TrySetResult();

        CompositionTarget.Rendering += OnRendering;
        try
        {
            await tcs.Task.WaitAsync(token);
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
        }
    }
}
