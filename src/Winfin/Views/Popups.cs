using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Winfin.Views;

/// <summary>
/// Windows 11 style popups: real desktop acrylic (blurs whatever is behind, including playing video) instead of
/// in-app acrylic, which cannot sample the video swap chain. Popups always follow the app theme, even over the
/// (always dark) player.
/// </summary>
public static partial class Popups
{
    public static T Acrylic<T>(T flyout) where T : FlyoutBase
    {
        var theme = App.Window?.CurrentTheme ?? ElementTheme.Default;
        switch (flyout)
        {
            case MenuFlyout menu:
                // Menus size their popup window to the menu itself, so the system backdrop fits exactly.
                flyout.SystemBackdrop = new DesktopAcrylicBackdrop();
                flyout.ShouldConstrainToRootBounds = false; // windowed popup, required for a system backdrop
                flyout.Opened += (_, _) => RoundPopupWindows();
                menu.MenuFlyoutPresenterStyle = PresenterStyle(typeof(MenuFlyoutPresenter), theme, menu.MenuFlyoutPresenterStyle, Microsoft.UI.Colors.Transparent);
                break;
            case Flyout f:
                // Flyout popup windows are larger than the panel (room for the shadow), so a system backdrop would
                // paint a translucent ring around it. Use a rounded, nearly opaque theme surface instead; in-app
                // acrylic isn't an option because it can't sample the video swap chain.
                var surface = theme == ElementTheme.Dark ? Windows.UI.Color.FromArgb(0xF5, 0x2B, 0x2B, 0x2B) : Windows.UI.Color.FromArgb(0xF7, 0xF9, 0xF9, 0xF9);
                f.FlyoutPresenterStyle = PresenterStyle(typeof(FlyoutPresenter), theme, f.FlyoutPresenterStyle, surface);
                break;
        }
        return flyout;
    }

    private static Style PresenterStyle(Type target, ElementTheme theme, Style? basedOn, Windows.UI.Color background)
    {
        var style = new Style(target);
        if (basedOn != null && basedOn.TargetType == target) style.BasedOn = basedOn;
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(background)));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
        return style;
    }

    private static void RoundPopupWindows()
    {
        try
        {
            EnumThreadWindows(GetCurrentThreadId(), static (hwnd, _) =>
            {
                if (IsWindowVisible(hwnd) && IsPopupWindow(hwnd))
                {
                    int preference = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int));
                }
                return true;
            }, 0);
        }
        catch { /* cosmetic only */ }
    }

    private static unsafe bool IsPopupWindow(nint hwnd)
    {
        char* buffer = stackalloc char[128];
        int length = GetClassNameW(hwnd, buffer, 128);
        return new string(buffer, 0, length).Contains("PopupWindowSiteBridge", StringComparison.Ordinal);
    }

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetClassNameW(nint hwnd, char* className, int maxCount);

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}