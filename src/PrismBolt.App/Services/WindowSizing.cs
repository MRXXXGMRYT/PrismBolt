using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace PrismBolt.App.Services;

/// <summary>
/// Fits a window's initial size inside the monitor work area and centers the clamped
/// window there. These windows use WindowStartupLocation="Manual" so WPF cannot center
/// the pre-clamp size and push the title bar off-screen. Monitor pixels are converted
/// with the window's real DPI read from GetDpiForWindow.
/// </summary>
internal static class WindowSizing
{
    private const uint MonitorDefaultToNearest = 2;

    public static void ClampToWorkArea(Window window, double margin = 16, Window? owner = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).EnsureHandle();
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var monitorSource = handle;
        if (owner is { IsVisible: true })
        {
            var ownerHandle = new WindowInteropHelper(owner).Handle;
            if (ownerHandle != IntPtr.Zero)
            {
                monitorSource = ownerHandle;
            }
        }

        var monitor = MonitorFromWindow(monitorSource, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var (scaleX, scaleY) = GetScale(window, handle);

        var workLeft = info.Work.Left / scaleX;
        var workTop = info.Work.Top / scaleY;
        var workWidth = (info.Work.Right - info.Work.Left) / scaleX;
        var workHeight = (info.Work.Bottom - info.Work.Top) / scaleY;

        var availableWidth = Math.Max(1, workWidth - margin);
        var availableHeight = Math.Max(1, workHeight - margin);

        window.MinWidth = Math.Min(window.MinWidth, availableWidth);
        window.MinHeight = Math.Min(window.MinHeight, availableHeight);

        var width = double.IsNaN(window.Width) ? window.ActualWidth : window.Width;
        var height = double.IsNaN(window.Height) ? window.ActualHeight : window.Height;
        window.Width = Math.Min(width, availableWidth);
        window.Height = Math.Min(height, availableHeight);

        var left = workLeft + ((workWidth - window.Width) / 2);
        var top = workTop + ((workHeight - window.Height) / 2);

        if (owner is { IsVisible: true } && TryGetWindowRect(owner, out var ownerRect))
        {
            var ownerLeft = ownerRect.Left / scaleX;
            var ownerTop = ownerRect.Top / scaleY;
            var ownerWidth = (ownerRect.Right - ownerRect.Left) / scaleX;
            var ownerHeight = (ownerRect.Bottom - ownerRect.Top) / scaleY;

            left = ownerLeft + ((ownerWidth - window.Width) / 2);
            top = ownerTop + ((ownerHeight - window.Height) / 2);
        }

        var maxLeft = Math.Max(workLeft, workLeft + workWidth - window.Width);
        var maxTop = Math.Max(workTop, workTop + workHeight - window.Height);

        window.Left = Math.Clamp(left, workLeft, maxLeft);
        window.Top = Math.Clamp(top, workTop, maxTop);
    }

    /// <summary>
    /// Centers an already measured window over its owner without resizing it. Used by
    /// SizeToContent dialogs where ClampToWorkArea's height fitting would collapse them.
    /// </summary>
    public static void CenterOverOwner(Window window, Window? owner)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (owner is not { IsVisible: true })
        {
            return;
        }

        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (double.IsNaN(width) || double.IsNaN(height))
        {
            return;
        }

        window.Left = owner.Left + ((owner.ActualWidth - width) / 2);
        window.Top = owner.Top + ((owner.ActualHeight - height) / 2);
    }

    private static (double ScaleX, double ScaleY) GetScale(Window window, IntPtr handle)
    {
        var dpi = GetDpiForWindow(handle);
        if (dpi > 0)
        {
            var scale = dpi / 96.0;
            return (scale, scale);
        }

        var wpfDpi = VisualTreeHelper.GetDpi(window);
        return (
            wpfDpi.DpiScaleX > 0 ? wpfDpi.DpiScaleX : 1,
            wpfDpi.DpiScaleY > 0 ? wpfDpi.DpiScaleY : 1);
    }

    private static bool TryGetWindowRect(Window window, out NativeRect rect)
    {
        rect = default;
        var handle = new WindowInteropHelper(window).Handle;
        return handle != IntPtr.Zero && GetWindowRect(handle, out rect);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
}
