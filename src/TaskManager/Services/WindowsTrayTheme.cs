using System.Runtime.Versioning;
using System.Security;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Win32;

namespace TaskManager.Services;

[SupportedOSPlatform("windows")]
internal static class WindowsTrayTheme
{
    private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const uint WM_SYSCOLORCHANGE = 0x0015;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint WM_THEMECHANGED = 0x031A;

    public static bool IsDark()
    {
        var colors = Application.Current?.PlatformSettings?.GetColorValues();
        if (colors?.ContrastPreference == ColorContrastPreference.High)
            return System.Drawing.SystemColors.Window.GetBrightness() < 0.5f;

        // In custom mode Windows allows opposite themes for the taskbar and apps.
        try
        {
            if (Registry.GetValue(Personalize, "SystemUsesLightTheme", null) is int light)
                return light == 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            // The user's personalization settings may be restricted.
        }

        return colors?.ThemeVariant != PlatformThemeVariant.Light;
    }

    public static void Watch(Window window, Action onChanged)
    {
        bool wasDark = IsDark();
        bool pending = false;

        // A system-only theme change may leave Avalonia's app colors unchanged.
        // The main HWND receives broadcasts even while minimized to the tray.
        nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
        {
            if (!pending && message is WM_SETTINGCHANGE or WM_THEMECHANGED or WM_SYSCOLORCHANGE)
            {
                pending = true;
                Dispatcher.UIThread.Post(Refresh);
            }
            return 0;
        }

        void Refresh()
        {
            if (!pending) return;
            pending = false;
            bool dark = IsDark();
            if (dark == wasDark) return;
            wasDark = dark;
            onChanged();
        }

        Win32Properties.AddWndProcHookCallback(window, OnMessage);
        window.Closed += (_, _) =>
        {
            pending = false;
            Win32Properties.RemoveWndProcHookCallback(window, OnMessage);
        };
    }
}
