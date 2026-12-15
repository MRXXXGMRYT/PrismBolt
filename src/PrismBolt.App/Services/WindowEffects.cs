using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PrismBolt.Core.Models;

namespace PrismBolt.App.Services;

public enum AppliedBackdrop
{
    None,
    Mica,
    Acrylic,
}

/// <summary>
/// Applies Windows 11 Mica / system Acrylic via DWM and falls back to the solid theme
/// background everywhere else. The Windows 10 legacy acrylic composition path is not used
/// because it washes out window content and destroys light-theme contrast (see OLD_LOG3).
/// </summary>
public static class WindowEffects
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;
    private const int DwmsbtTransientWindow = 3;

    public static int WindowsBuild => Environment.OSVersion.Version.Build;

    public static bool SupportsMica => WindowsBuild >= 22621;

    public static AppliedBackdrop Apply(Window window, WindowBackdropMode mode, bool isDark)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        if (handle == IntPtr.Zero)
        {
            return AppliedBackdrop.None;
        }

        SetImmersiveDarkMode(handle, isDark);
        SetRoundedCorners(handle);

        var desired = ResolveBackdrop(mode);
        var applied = AppliedBackdrop.None;

        switch (desired)
        {
            case AppliedBackdrop.Mica when SupportsMica:
                if (TryEnableDwmBackdrop(handle, DwmsbtMainWindow))
                {
                    applied = AppliedBackdrop.Mica;
                }

                break;

            case AppliedBackdrop.Acrylic when SupportsMica:
                if (TryEnableDwmBackdrop(handle, DwmsbtTransientWindow))
                {
                    applied = AppliedBackdrop.Acrylic;
                }

                break;
        }

        if (applied == AppliedBackdrop.None && SupportsMica)
        {
            DisableDwmBackdrop(handle);
        }

        return applied;
    }

    private static AppliedBackdrop ResolveBackdrop(WindowBackdropMode mode) => mode switch
    {
        WindowBackdropMode.Solid => AppliedBackdrop.None,
        WindowBackdropMode.Mica => SupportsMica ? AppliedBackdrop.Mica : AppliedBackdrop.None,
        WindowBackdropMode.Acrylic => SupportsMica ? AppliedBackdrop.Acrylic : AppliedBackdrop.None,
        _ => SupportsMica ? AppliedBackdrop.Mica : AppliedBackdrop.None,
    };

    private static void SetImmersiveDarkMode(IntPtr handle, bool isDark)
    {
        try
        {
            var value = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
        }
        catch
        {
            // Older builds simply ignore the attribute.
        }
    }

    private static void SetRoundedCorners(IntPtr handle)
    {
        if (WindowsBuild < 22000)
        {
            return;
        }

        try
        {
            var preference = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch
        {
        }
    }

    private static bool TryEnableDwmBackdrop(IntPtr handle, int backdrop)
    {
        try
        {
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (DwmExtendFrameIntoClientArea(handle, ref margins) != 0)
            {
                return false;
            }

            var value = backdrop;
            var hr = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref value, sizeof(int));
            return hr == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void DisableDwmBackdrop(IntPtr handle)
    {
        try
        {
            var none = DwmsbtNone;
            _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref none, sizeof(int));
            var margins = default(Margins);
            _ = DwmExtendFrameIntoClientArea(handle, ref margins);
        }
        catch
        {
        }
    }

    /// <summary>Returns the brush that should be used as the window's own Background.</summary>
    public static Brush WindowBackgroundFor(AppliedBackdrop backdrop, Brush solidBackground) =>
        backdrop == AppliedBackdrop.None ? solidBackground : Brushes.Transparent;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
