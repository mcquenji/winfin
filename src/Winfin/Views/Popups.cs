using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Winfin.Views;

/// <summary>
/// Popup styling shared by menus and flyouts: a rounded, nearly opaque surface in the app theme, so popups read
/// cleanly over bright video and page content alike and always follow the app theme, even over the (always
/// dark) player.
/// </summary>
/// <remarks>
/// A system backdrop (desktop acrylic) is deliberately not used: it needs a windowed popup, and those windows are
/// larger than the menu (room for the drop shadow), so the acrylic painted a translucent rectangle around every
/// menu. In-app acrylic can't sample the video swap chain either.
/// </remarks>
public static class Popups
{
    public static T Themed<T>(T flyout) where T : FlyoutBase
    {
        var theme = App.Window?.CurrentTheme ?? ElementTheme.Default;
        var surface = theme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0xF7, 0xF9, 0xF9, 0xF9)
            : Windows.UI.Color.FromArgb(0xF5, 0x2B, 0x2B, 0x2B);
        switch (flyout)
        {
            case MenuFlyout menu:
                menu.MenuFlyoutPresenterStyle = PresenterStyle(typeof(MenuFlyoutPresenter), theme, menu.MenuFlyoutPresenterStyle, surface);
                break;
            case Flyout f:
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
}
