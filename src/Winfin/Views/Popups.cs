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
public static class Popups
{
    public static T Acrylic<T>(T flyout) where T : FlyoutBase
    {
        flyout.SystemBackdrop = new DesktopAcrylicBackdrop();
        flyout.ShouldConstrainToRootBounds = false; // windowed popup, required for a system backdrop
        var theme = App.Window?.CurrentTheme ?? ElementTheme.Default;
        switch (flyout)
        {
            case MenuFlyout menu:
                menu.MenuFlyoutPresenterStyle = PresenterStyle(typeof(MenuFlyoutPresenter), theme, menu.MenuFlyoutPresenterStyle);
                break;
            case Flyout f:
                f.FlyoutPresenterStyle = PresenterStyle(typeof(FlyoutPresenter), theme, f.FlyoutPresenterStyle);
                break;
        }
        return flyout;
    }

    private static Style PresenterStyle(Type target, ElementTheme theme, Style? basedOn)
    {
        var style = new Style(target);
        if (basedOn != null && basedOn.TargetType == target) style.BasedOn = basedOn;
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
        return style;
    }
}
