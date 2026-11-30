using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class SearchPage : Page
{
    private sealed record Group(string Title, string Types, bool Landscape, int Collapsed);

    // How many results a group shows before "Show all": two rows of posters / landscape cards on a typical window.
    private static readonly Group[] Groups =
    [
        new("Movies", "Movie", false, 12),
        new("Shows", "Series", false, 12),
        new("Episodes", "Episode", true, 8),
        new("Collections", "BoxSet", false, 6),
        new("People", "Person", false, 6),
    ];

    private CancellationTokenSource? _cts;
    private string _query = "";

    public SearchPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string query) return;
        App.Window.SetSearchText(query);
        if (e.NavigationMode == NavigationMode.Back && query == _query && Sections.Children.Count > 0) return;
        _query = query;
        _ = SearchAsync(query);
    }

    private async Task SearchAsync(string query)
    {
        TitleText.Text = $"Results for “{query}”";
        SummaryText.Text = "";
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Sections.Children.Clear();
        EmptyText.Visibility = Visibility.Collapsed;
        Busy.IsActive = true;

        var tasks = Groups.Select(g => App.Client.GetItemsAsync(new JellyfinClient.ItemQuery
        {
            SearchTerm = query, IncludeItemTypes = g.Types, Limit = 100,
        }, cts.Token)).ToList();
        try { await Task.WhenAll(tasks); } catch { /* handled per group below */ }
        if (cts.IsCancellationRequested) return;
        Busy.IsActive = false;

        int total = 0, failed = 0;
        for (int i = 0; i < Groups.Length; i++)
        {
            var g = Groups[i];
            if (!tasks[i].IsCompletedSuccessfully)
            {
                failed++;
                Log.Warn($"Search group {g.Title} failed: {tasks[i].Exception?.GetBaseException().Message}");
                AddFailedGroup(g, query);
                continue;
            }
            var items = Rank(tasks[i].Result.Items, query);
            total += items.Count;
            if (items.Count > 0) AddGroup(g, items);
        }
        SummaryText.Text = total == 0 ? "" : total == 1 ? "1 result" : $"{total} results";
        EmptyTitle.Text = $"No results for “{query}”";
        EmptyText.Visibility = total == 0 && failed == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Exact title matches first, then titles starting with the query, then word starts, then the rest.</summary>
    private static List<BaseItemDto> Rank(List<BaseItemDto> items, string query)
    {
        var q = query.Trim();
        int Score(BaseItemDto i)
        {
            var name = i.Name ?? "";
            if (name.Equals(q, StringComparison.CurrentCultureIgnoreCase)) return 0;
            if (name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)) return 1;
            if (name.Contains(" " + q, StringComparison.CurrentCultureIgnoreCase)) return 2;
            if (i.IsEpisode && (i.SeriesName ?? "").StartsWith(q, StringComparison.CurrentCultureIgnoreCase)) return 3;
            return 4;
        }
        return items.Select((item, index) => (item, index)).OrderBy(x => Score(x.item)).ThenBy(x => x.index).Select(x => x.item).ToList();
    }

    private void AddGroup(Group g, List<BaseItemDto> items)
    {
        var all = items.Select(x => new ItemViewModel(x, landscapeSeriesArt: g.Landscape, episodeTitleFirst: true)).ToList();
        bool collapsible = all.Count > g.Collapsed;

        var grid = new GridView
        {
            ItemTemplate = (DataTemplate)Application.Current.Resources[g.Landscape ? "LandscapeCardTemplate" : "PosterCardTemplate"],
            ItemsSource = collapsible ? all.Take(g.Collapsed).ToList() : all,
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            Margin = new Thickness(0, 0, -14, 0),
        };
        ScrollViewer.SetVerticalScrollMode(grid, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);
        grid.ItemContainerStyle = new Style(typeof(GridViewItem)) { BasedOn = (Style)Application.Current.Resources["DefaultGridViewItemStyle"] };
        grid.ItemContainerStyle.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 14, 18)));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, g.Title);
        grid.ItemClick += Navigator.OnItemClick;
        Navigator.AttachContextMenu(grid);

        var header = new Grid { Margin = new Thickness(0, 28, 0, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = g.Title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        header.Children.Add(title);
        var count = new TextBlock { Text = all.Count.ToString(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
        Grid.SetColumn(count, 1);
        header.Children.Add(count);
        if (collapsible)
        {
            var label = new TextBlock { Text = $"Show all {all.Count}" };
            var chevron = new FontIcon { Glyph = "", FontSize = 12 };
            var toggle = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, chevron } },
            };
            bool expanded = false;
            toggle.Click += (_, _) =>
            {
                expanded = !expanded;
                grid.ItemsSource = expanded ? all : all.Take(g.Collapsed).ToList();
                label.Text = expanded ? "Show fewer" : $"Show all {all.Count}";
                chevron.Glyph = expanded ? "" : "";
            };
            Grid.SetColumn(toggle, 2);
            header.Children.Add(toggle);
        }

        Sections.Children.Add(header);
        Sections.Children.Add(grid);
    }

    private void AddFailedGroup(Group g, string query)
    {
        var bar = new InfoBar
        {
            Title = $"Couldn't search {g.Title.ToLowerInvariant()}",
            Message = "The server didn't answer in time.",
            Severity = InfoBarSeverity.Warning,
            IsOpen = true,
            IsClosable = false,
            Margin = new Thickness(0, 24, 0, 0),
        };
        var retry = new Button { Content = "Try again" };
        retry.Click += (_, _) => _ = SearchAsync(query);
        bar.ActionButton = retry;
        Sections.Children.Add(bar);
    }

    private void EditSearch_Click(object sender, RoutedEventArgs e) => App.Window.FocusSearch(selectAll: true);
}
