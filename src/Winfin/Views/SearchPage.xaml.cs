using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class SearchPage : Page
{
    private sealed record Group(string Title, string Types, bool Landscape);

    private static readonly Group[] Groups =
    [
        new("Movies", "Movie", false),
        new("Shows", "Series", false),
        new("Episodes", "Episode", true),
        new("Collections", "BoxSet", false),
        new("People", "Person", false),
    ];

    private const int FirstPage = 60;
    private CancellationTokenSource? _cts;
    private string _query = "";

    /// <summary>One slot per group, in a stable order while results stream in.</summary>
    private readonly Dictionary<Group, StackPanel> _slots = new();
    private readonly Dictionary<Group, int> _bestScore = new();
    private readonly Dictionary<Group, int> _counts = new();
    /// <summary>Groups whose last request failed; they show an inline "Try again".</summary>
    private readonly HashSet<Group> _failed = new();
    private int _pending;

    private void UpdateSummary()
    {
        int total = _counts.Values.Sum();
        SummaryText.Text = total == 0 ? "" : total == 1 ? "1 result" : $"{total:N0} results";
    }

    public SearchPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string query) return;
        App.Window.SetSearchText(query);
        if (e.NavigationMode == NavigationMode.Back && query == _query && Sections.Children.Count > 0) return;
        _query = query;
        _ = SearchAsync(query);
    }

    /// <summary>
    /// All groups are requested at once and each one appears as soon as it arrives. When everything is in, the
    /// group holding the best title match moves to the top.
    /// </summary>
    private async Task SearchAsync(string query)
    {
        TitleText.Text = $"Results for “{query}”";
        SummaryText.Text = "Searching…";
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Sections.Children.Clear();
        _slots.Clear();
        _bestScore.Clear();
        _counts.Clear();
        _failed.Clear();
        EmptyText.Visibility = Visibility.Collapsed;
        AllFailed.Visibility = Visibility.Collapsed;
        Busy.IsActive = true;
        foreach (var g in Groups)
        {
            var slot = new StackPanel();
            _slots[g] = slot;
            Sections.Children.Add(slot);
        }

        int total = 0;
        _pending = Groups.Length;
        async Task Run(Group g)
        {
            var result = await LoadGroupAsync(g, query, cts.Token);
            if (cts.IsCancellationRequested) return;
            _pending--;
            if (result is int count) total += count;
            if (Sections.Children.Count > 0 && _slots.Values.Any(s => s.Children.Count > 0)) Busy.IsActive = false;
            SummaryText.Text = _pending > 0
                ? (total > 0 ? $"{total} results so far, still searching…" : "Searching…")
                : "";
        }
        await Task.WhenAll(Groups.Select(Run));
        if (cts.IsCancellationRequested) return;
        Busy.IsActive = false;

        if (_failed.Count == Groups.Length)
        {
            // Nothing came back at all: one recovery state rather than five identical errors.
            Sections.Children.Clear();
            AllFailed.Visibility = Visibility.Visible;
            Announce("Search failed. The server didn't respond.");
        }
        else
        {
            // Groups keep their fixed slots (Movies, Shows, Episodes, ...): nothing moves once someone starts scanning.
            UpdateResultState();
            Announce(EmptyText.Visibility == Visibility.Visible ? $"No matches for {query}" : SummaryText.Text);
        }
        App.DevReady("search");
    }

    /// <summary>
    /// Count and empty state for what is on screen now. Also runs after a single group's "Try again", so a retry
    /// that comes back empty everywhere says "No matches" instead of leaving a blank page.
    /// </summary>
    private void UpdateResultState()
    {
        UpdateSummary();
        EmptyTitle.Text = "No matches";
        bool empty = _pending == 0 && _failed.Count == 0 && _counts.Values.Sum() == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Loads one group into its slot. Returns its result count, or null when it failed.</summary>
    private async Task<int?> LoadGroupAsync(Group g, string query, CancellationToken ct)
    {
        var slot = _slots[g];
        try
        {
            var res = await App.Client.GetItemsAsync(new JellyfinClient.ItemQuery { SearchTerm = query, IncludeItemTypes = g.Types, Limit = FirstPage }, ct);
            if (ct.IsCancellationRequested) return 0;
            slot.Children.Clear();
            _failed.Remove(g);
            var items = Rank(res.Items, query);
            int count = Math.Max(res.TotalRecordCount, items.Count);
            _counts[g] = count;
            if (items.Count > 0)
            {
                _bestScore[g] = Score(items[0], query);
                BuildGroup(slot, g, items, count, query);
            }
            return count;
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception ex)
        {
            Log.Warn($"Search group {g.Title} failed: {ex.Message}");
            if (ct.IsCancellationRequested) return 0;
            slot.Children.Clear();
            _failed.Add(g);
            _counts.Remove(g);
            var bar = new InfoBar
            {
                Title = $"Couldn't search {g.Title.ToLowerInvariant()}",
                Message = "The server didn't respond.",
                Severity = InfoBarSeverity.Warning,
                IsOpen = true,
                IsClosable = false,
                Margin = new Thickness(0, 24, 0, 0),
            };
            var retry = new Button { Content = "Try again" };
            retry.Click += async (_, _) =>
            {
                // A newer search owns the page now: its slots must not receive this query's results.
                if (query != _query || !_slots.TryGetValue(g, out var current) || current != slot) return;
                retry.IsEnabled = false;
                var token = _cts?.Token ?? default;
                await LoadGroupAsync(g, query, token);
                if (!token.IsCancellationRequested && query == _query) UpdateResultState();
            };
            bar.ActionButton = retry;
            slot.Children.Add(bar);
            return null;
        }
    }

    private static int Score(BaseItemDto i, string query)
    {
        var q = query.Trim();
        var name = i.Name ?? "";
        if (name.Equals(q, StringComparison.CurrentCultureIgnoreCase)) return 0;
        if (name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)) return 1;
        if (name.Contains(" " + q, StringComparison.CurrentCultureIgnoreCase)) return 2;
        if (i.IsEpisode && (i.SeriesName ?? "").StartsWith(q, StringComparison.CurrentCultureIgnoreCase)) return 3;
        return 4;
    }

    /// <summary>Exact title matches first, then titles starting with the query, then word starts, then the rest.</summary>
    internal static List<BaseItemDto> Rank(List<BaseItemDto> items, string query)
        => items.Select((item, index) => (item, index)).OrderBy(x => Score(x.item, query)).ThenBy(x => x.index).Select(x => x.item).ToList();

    /// <summary>Cards that fit in one row of the results column.</summary>
    private int PerRow(bool landscape)
    {
        double width = Math.Max(320, Sections.ActualWidth > 0 ? Sections.ActualWidth : ActualWidth - 72);
        double card = (landscape ? (double)Application.Current.Resources["LandscapeWidth"] : (double)Application.Current.Resources["PosterWidth"]) + 14;
        return Math.Max(1, (int)((width + 14) / card));
    }

    private void BuildGroup(StackPanel slot, Group g, List<BaseItemDto> items, int total, string query)
    {
        var all = items.Select(x => new ItemViewModel(x, landscapeSeriesArt: g.Landscape, episodeTitleFirst: true)).ToList();
        int collapsed = PerRow(g.Landscape) * 2; // two full rows
        bool collapsible = total > collapsed;

        var grid = new GridView
        {
            ItemTemplate = (DataTemplate)Application.Current.Resources[g.Landscape ? "LandscapeCardTemplate" : "PosterCardTemplate"],
            ItemsSource = collapsible ? all.Take(collapsed).ToList() : all,
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            Margin = new Thickness(0, 0, -14, 0),
        };
        ScrollViewer.SetVerticalScrollMode(grid, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);
        grid.ItemContainerStyle = new Style(typeof(GridViewItem)) { BasedOn = (Style)Application.Current.Resources["DefaultGridViewItemStyle"] };
        grid.ItemContainerStyle.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 14, 18)));
        AutomationProperties.SetName(grid, $"{g.Title}, {total} results");
        grid.ItemClick += Navigator.OnItemClick;
        Navigator.AttachContextMenu(grid);

        var header = new Grid { Margin = new Thickness(0, 28, 0, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = g.Title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        header.Children.Add(title);
        var count = new TextBlock { Text = total.ToString("N0"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
        Grid.SetColumn(count, 1);
        header.Children.Add(count);
        if (collapsible)
        {
            var label = new TextBlock { Text = $"Show all {total:N0}" };
            var chevron = new FontIcon { Glyph = "", FontSize = 12 };
            var toggle = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, chevron } },
            };
            AutomationProperties.SetName(toggle, $"Show all {total} {g.Title.ToLowerInvariant()}");
            bool expanded = false;
            void SetLabel(string text)
            {
                label.Text = text;
                AutomationProperties.SetName(toggle, $"{text}: {g.Title.ToLowerInvariant()}");
            }
            toggle.Click += async (_, _) =>
            {
                if (!expanded && all.Count < total)
                {
                    // The first request is capped; fetch the rest when someone actually wants all of them.
                    toggle.IsEnabled = false;
                    SetLabel("Loading…");
                    try
                    {
                        var more = await App.Client.GetItemsAsync(new JellyfinClient.ItemQuery { SearchTerm = query, IncludeItemTypes = g.Types, StartIndex = all.Count, Limit = total - all.Count });
                        all.AddRange(more.Items.Select(x => new ItemViewModel(x, landscapeSeriesArt: g.Landscape, episodeTitleFirst: true)));
                    }
                    catch (Exception ex)
                    {
                        // Keep what's shown; the same button becomes the retry.
                        Log.Warn("Loading more results failed: " + ex.Message);
                        toggle.IsEnabled = true;
                        SetLabel("Couldn't load the rest. Try again");
                        return;
                    }
                    toggle.IsEnabled = true;
                }
                expanded = !expanded;
                grid.ItemsSource = expanded ? all : all.Take(collapsed).ToList();
                SetLabel(expanded ? "Show fewer" : $"Show all {total:N0}");
                chevron.Glyph = expanded ? "\uE70E" : "\uE70D";
            };
            Grid.SetColumn(toggle, 2);
            header.Children.Add(toggle);
        }

        slot.Children.Add(header);
        slot.Children.Add(grid);
    }

    private void Announce(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var peer = FrameworkElementAutomationPeer.FromElement(SummaryText) ?? FrameworkElementAutomationPeer.CreatePeerForElement(SummaryText);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "search");
    }

    private void EditSearch_Click(object sender, RoutedEventArgs e) => App.Window.FocusSearch(selectAll: true);

    private void RetryAll_Click(object sender, RoutedEventArgs e) => _ = SearchAsync(_query);
}
