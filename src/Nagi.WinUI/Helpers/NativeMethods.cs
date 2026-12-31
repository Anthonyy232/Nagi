// Copyright (c) Microsoft Corporation.  All rights reserved.
// Taskbar interop adapted from Wox and the Windows API Code Pack.
// https://github.com/Wox-launcher/Wox/blob/master/Wox.Infrastructure/Windows/Taskbar/TaskbarNativeMethods.cs

using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Nagi.WinUI.Helpers;

internal static class NativeMethods
{
    private const double DefaultDpi = 96;

    // Segoe Fluent Icons, rounded window corners and the Windows 11 acrylic look need build 22000.
    internal static bool IsWindows11OrNewer => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    internal static double GetDpiScale(nint hwnd)
    {
        var dpi = PInvoke.GetDpiForWindow((HWND)hwnd);
        return dpi == 0 ? 1 : dpi / DefaultDpi;
    }

    internal static PointInt32 GetCursorPosition() =>
        PInvoke.GetCursorPos(out var point) ? new PointInt32(point.X, point.Y) : default;

    // Windows can return a sentinel for the previous procedure. Pass it unchanged to CallWindowProcW.
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    internal static extern LRESULT CallWindowProc(nint previous, HWND window, uint message, WPARAM wParam, LPARAM lParam);
}
