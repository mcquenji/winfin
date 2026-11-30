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
/// Every popup is drawn inside the app window, without a system backdrop. WinUI's default menu style puts a desktop
/// acrylic backdrop on the menu's own popup window. That window is a plain rectangle and larger than the menu, so the
/// acrylic showed as a halo around menus or as square corners behind their rounded edge. Drawn in the window, the
/// menu is just its rounded border and the usual shadow. In-app acrylic isn't used either: it can't sample the video
/// swap chain.
/// </remarks>
public static class Popups
{
    public static T Themed<T>(T flyout) where T : FlyoutBase
    {
        var theme = App.Window?.CurrentTheme ?? ElementTheme.Default;
        var surface = theme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0xF7, 0xF9, 0xF9, 0xF9)
            : Windows.UI.Color.FromArgb(0xF5, 0x2B, 0x2B, 0x2B);
        var stroke = theme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0x0F, 0x00, 0x00, 0x00)
            : Windows.UI.Color.FromArgb(0x33, 0x00, 0x00, 0x00);
        flyout.ShouldConstrainToRootBounds = true;
        flyout.SystemBackdrop = null;
        switch (flyout)
        {
            case MenuFlyout menu:
                menu.MenuFlyoutPresenterStyle = PresenterStyle(typeof(MenuFlyoutPresenter), theme, menu.MenuFlyoutPresenterStyle, surface, stroke);
                break;
            case Flyout f:
                f.FlyoutPresenterStyle = PresenterStyle(typeof(FlyoutPresenter), theme, f.FlyoutPresenterStyle, surface, stroke);
                break;
        }
        return flyout;
    }

    private static Style PresenterStyle(Type target, ElementTheme theme, Style? basedOn, Windows.UI.Color background, Windows.UI.Color stroke)
    {
        var style = new Style(target);
        if (basedOn != null && basedOn.TargetType == target) style.BasedOn = basedOn;
        // The default menu style adds a desktop acrylic backdrop (see remarks). App.xaml has a menu style that clears
        // it: code can't, a Setter refuses a null value.
        else if (target == typeof(MenuFlyoutPresenter) && Application.Current.Resources.TryGetValue("WinfinMenuFlyoutPresenterStyle", out var menuStyle))
            style.BasedOn = (Style)menuStyle;
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(background)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(stroke)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
        return style;
    }
}
