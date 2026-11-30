using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Winfin.Core;

/// <summary>
/// Accent (primary) buttons use the user's Windows accent color, and with some accents the default fill/text pair
/// falls below WCAG's 4.5:1 for normal text. This picks, per theme, the accent shade whose text color reaches
/// 4.5:1 (preferring the shade Fluent would use) and applies it to accent buttons in every state.
/// </summary>
public static class AccentContrast
{
    public static void Apply(ResourceDictionary appResources)
    {
        try
        {
            var ui = new UISettings();
            Color C(UIColorType t) => ui.GetColorValue(t);
            var black = Color.FromArgb(255, 0, 0, 0);
            var white = Color.FromArgb(255, 255, 255, 255);

            var dark = Pick([(C(UIColorType.AccentLight2), black), (C(UIColorType.AccentLight1), black), (C(UIColorType.AccentLight3), black),
                             (C(UIColorType.Accent), white), (C(UIColorType.AccentDark1), white)]);
            var light = Pick([(C(UIColorType.AccentDark1), white), (C(UIColorType.Accent), white), (C(UIColorType.AccentDark2), white),
                              (C(UIColorType.AccentDark3), white), (C(UIColorType.AccentLight2), black)]);

            var themes = new ResourceDictionary();
            themes.ThemeDictionaries["Default"] = Dictionary(dark);
            themes.ThemeDictionaries["Dark"] = Dictionary(dark);
            themes.ThemeDictionaries["Light"] = Dictionary(light);
            appResources.MergedDictionaries.Add(themes);
        }
        catch (Exception e) { Log.Warn("Accent contrast setup failed: " + e.Message); }
    }

    private static (Color fill, Color text) Pick((Color fill, Color text)[] candidates)
        => candidates.FirstOrDefault(c => Ratio(c.fill, c.text) >= 4.5, candidates[0]);

    private static ResourceDictionary Dictionary((Color fill, Color text) pair)
    {
        // Hover and pressed move the fill away from the text color, so contrast only ever improves.
        var away = Luminance(pair.text) < 0.5 ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0);
        var d = new ResourceDictionary();
        d["AccentButtonBackground"] = new SolidColorBrush(pair.fill);
        d["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Mix(pair.fill, away, 0.10));
        d["AccentButtonBackgroundPressed"] = new SolidColorBrush(Mix(pair.fill, away, 0.20));
        d["AccentButtonForeground"] = new SolidColorBrush(pair.text);
        d["AccentButtonForegroundPointerOver"] = new SolidColorBrush(pair.text);
        d["AccentButtonForegroundPressed"] = new SolidColorBrush(pair.text);
        return d;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static double Ratio(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }
}
