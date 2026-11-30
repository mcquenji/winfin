using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Winfin.Views;

/// <summary>
/// Popup styling shared by menus and flyouts: a rounded acrylic surface in the app theme (also over the always-dark
/// player), drawn inside the app window.
/// </summary>
/// <remarks>
/// WinUI normally draws menus and suggestion lists in popup windows of their own, with a desktop acrylic backdrop.
/// Such a window is a plain rectangle and larger than the menu, so the acrylic showed as a halo around menus or as
/// square corners behind their rounded edge. Drawn inside the app window, a popup is just its rounded border and the
/// usual shadow, and in-app acrylic blurs whatever is behind it, the video included.
/// </remarks>
public static class Popups
{
    public static T Themed<T>(T flyout) where T : FlyoutBase
    {
        var theme = App.Window?.CurrentTheme ?? ElementTheme.Default;
        var stroke = theme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0x0F, 0x00, 0x00, 0x00)
            : Windows.UI.Color.FromArgb(0x33, 0x00, 0x00, 0x00);
        flyout.ShouldConstrainToRootBounds = true;
        flyout.SystemBackdrop = null;
        switch (flyout)
        {
            case MenuFlyout menu:
                menu.MenuFlyoutPresenterStyle = PresenterStyle(typeof(MenuFlyoutPresenter), theme, menu.MenuFlyoutPresenterStyle, stroke);
                break;
            case Flyout f:
                f.FlyoutPresenterStyle = PresenterStyle(typeof(FlyoutPresenter), theme, f.FlyoutPresenterStyle, stroke);
                break;
        }
        return flyout;
    }

    /// <summary>Fluent's default acrylic (the one Windows uses for menus and flyouts) for a light or dark surface.</summary>
    public static AcrylicBrush Acrylic(ElementTheme theme) => theme == ElementTheme.Light
        ? new AcrylicBrush
        {
            TintColor = Windows.UI.Color.FromArgb(0xFF, 0xFC, 0xFC, 0xFC),
            TintOpacity = 0,
            TintLuminosityOpacity = 0.85,
            FallbackColor = Windows.UI.Color.FromArgb(0xFF, 0xF9, 0xF9, 0xF9),
        }
        : new AcrylicBrush
        {
            TintColor = Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C),
            TintOpacity = 0.15,
            TintLuminosityOpacity = 0.96,
            FallbackColor = Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C),
        };

    /// <summary>
    /// Keeps an AutoSuggestBox's suggestion list inside the app window (WinUI puts it in a popup window of its own),
    /// so its acrylic blurs the page behind it and it gets no halo.
    /// </summary>
    public static void KeepSuggestionsInWindow(AutoSuggestBox box)
    {
        void Apply()
        {
            if (Shelf.FindChild<Popup>(box) is { } popup) popup.ShouldConstrainToRootBounds = true;
        }
        if (box.IsLoaded) Apply();
        box.Loaded += (_, _) => Apply();
    }

    private static Style PresenterStyle(Type target, ElementTheme theme, Style? basedOn, Windows.UI.Color stroke)
    {
        var style = new Style(target);
        if (basedOn != null && basedOn.TargetType == target) style.BasedOn = basedOn;
        // The default menu style adds a desktop acrylic backdrop (see remarks). App.xaml has a menu style that clears
        // it: code can't, a Setter refuses a null value.
        else if (target == typeof(MenuFlyoutPresenter) && Application.Current.Resources.TryGetValue("WinfinMenuFlyoutPresenterStyle", out var menuStyle))
            style.BasedOn = (Style)menuStyle;
        style.Setters.Add(new Setter(Control.BackgroundProperty, Acrylic(theme)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(stroke)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
        return style;
    }
}
