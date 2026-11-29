using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class SearchPage : Page
{
    private CancellationTokenSource? _cts;

    public SearchPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string query) return;
        TitleText.Text = $"Results for “{query}”";
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        while (Sections.Children.Count > 2) Sections.Children.RemoveAt(2);
        EmptyText.Visibility = Visibility.Collapsed;
        Busy.IsActive = true;
        try
        {
            var groups = new (string title, string types, bool landscape)[]
            {
                ("Movies", "Movie", false),
                ("Shows", "Series", false),
                ("Episodes", "Episode", true),
                ("Collections", "BoxSet", false),
                ("People", "Person", false),
            };
            var tasks = groups.Select(g => App.Client.GetItemsAsync(new JellyfinClient.ItemQuery
            {
                SearchTerm = query, IncludeItemTypes = g.types, Limit = 40, SortBy = "SortName",
            }, cts.Token)).ToList();
            await Task.WhenAll(tasks);
            int total = 0;
            for (int i = 0; i < groups.Length; i++)
            {
                var items = tasks[i].Result.Items;
                total += items.Count;
                if (items.Count == 0) continue;
                Sections.Children.Add(new TextBlock { Text = groups[i].title, Style = (Style)Application.Current.Resources["SectionHeaderStyle"] });
                var list = new ListView
                {
                    Style = (Style)Application.Current.Resources["HorizontalRowListView"],
                    ItemTemplate = (DataTemplate)Application.Current.Resources[groups[i].landscape ? "LandscapeCardTemplate" : "PosterCardTemplate"],
                    ItemsSource = items.Select(x => new ItemViewModel(x, landscapeSeriesArt: groups[i].landscape)).ToList(),
                };
                list.ItemClick += Navigator.OnItemClick;
                Navigator.AttachContextMenu(list);
                Sections.Children.Add(list);
            }
            EmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Window.ShowMessage("Search failed", ex.Message, InfoBarSeverity.Error); }
        finally { if (!cts.IsCancellationRequested) Busy.IsActive = false; }
    }
}
