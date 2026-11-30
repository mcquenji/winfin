using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Winfin.Views;

/// <summary>
/// Header for a horizontal shelf: title, optional count and "See all", plus previous/next buttons that appear only
/// when the row overflows, so mouse users don't have to find the thin horizontal scrollbar.
/// </summary>
public static class Shelf
{
    public static Grid Header(string title, ListViewBase list, Action? seeAll = null, string? count = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 28, 0, 10), ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(titleText, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        grid.Children.Add(titleText);
        if (count != null)
        {
            var countText = new TextBlock
            {
                Text = count,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            Grid.SetColumn(countText, 1);
            grid.Children.Add(countText);
        }

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        if (seeAll != null)
        {
            var more = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { new TextBlock { Text = "See all" }, new FontIcon { Glyph = "", FontSize = 12 } },
                },
                Margin = new Thickness(0, 0, 8, 0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, $"See all: {title}");
            more.Click += (_, _) => seeAll();
            right.Children.Add(more);
        }

        var prev = Arrow("", $"Scroll {title} left");
        var next = Arrow("", $"Scroll {title} right");
        right.Children.Add(prev);
        right.Children.Add(next);

        ScrollViewer? sv = null;
        void Update()
        {
            if (sv == null) return;
            bool overflow = sv.ScrollableWidth > 1;
            prev.Visibility = next.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            prev.IsEnabled = sv.HorizontalOffset > 1;
            next.IsEnabled = sv.HorizontalOffset < sv.ScrollableWidth - 1;
        }
        void Page(int dir)
        {
            if (sv == null) return;
            // The row bleeds into the page's right margin; page by the visible width minus that bleed and a peek.
            double step = Math.Max(200, sv.ViewportWidth - 120);
            sv.ChangeView(Math.Clamp(sv.HorizontalOffset + dir * step, 0, sv.ScrollableWidth), null, null);
        }
        prev.Click += (_, _) => Page(-1);
        next.Click += (_, _) => Page(1);

        void Hook()
        {
            if (sv != null) return;
            sv = FindChild<ScrollViewer>(list);
            if (sv == null) return;
            sv.ViewChanged += (_, _) => Update();
            sv.RegisterPropertyChangedCallback(ScrollViewer.ScrollableWidthProperty, (_, _) => Update());
            sv.RegisterPropertyChangedCallback(ScrollViewer.ViewportWidthProperty, (_, _) => Update());
            Update();
        }
        if (list.IsLoaded) Hook();
        list.Loaded += (_, _) => Hook();
        prev.Visibility = next.Visibility = Visibility.Collapsed;
        return grid;
    }

    private static Button Arrow(string glyph, string name)
    {
        var b = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
        };
        ToolTipService.SetToolTip(b, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    public static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is T found) return found;
        }
        return null;
    }
}
