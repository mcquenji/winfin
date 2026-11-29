using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class HomePage : Page
{
    private DateTime _loadedAt;
    private readonly Dictionary<string, (StackPanel section, ObservableCollection<ItemViewModel> items)> _sections = new();

    public HomePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var hour = DateTime.Now.Hour;
        var greet = hour < 5 ? "Good night" : hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
        Greeting.Text = $"{greet}, {App.Settings.Current.UserName}";
        // Refresh resume/next-up when coming back (e.g. after watching), but not on every tiny navigation.
        if (e.NavigationMode != NavigationMode.Back || DateTime.UtcNow - _loadedAt > TimeSpan.FromSeconds(5))
            await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loadedAt = DateTime.UtcNow;
        try
        {
            var resumeTask = App.Client.GetResumeAsync(20);
            var nextUpTask = App.Client.GetNextUpAsync(20);
            var viewsTask = App.Client.GetUserViewsAsync();
            await Task.WhenAll(resumeTask, nextUpTask, viewsTask);

            SetSection("resume", "Continue watching", resumeTask.Result.Items, landscape: true, play: true, order: 0);
            SetSection("nextup", "Next up", nextUpTask.Result.Items, landscape: true, play: true, order: 1);

            int order = 2;
            var latestTasks = viewsTask.Result.Items
                .Where(v => v.CollectionType is "movies" or "tvshows" or "homevideos" or "musicvideos" or "boxsets" or null)
                .Select(v => (view: v, task: App.Client.GetLatestAsync(v.Id, 20)))
                .ToList();
            foreach (var (view, task) in latestTasks)
            {
                List<BaseItemDto> items;
                try { items = await task; } catch { continue; }
                SetSection("latest:" + view.Id, $"Recently added in {view.Name}", items, landscape: false, play: false, order: order++, library: view);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Home load failed: " + ex.Message);
            App.Window.ShowMessage("Couldn't load home", ex.Message, InfoBarSeverity.Error);
        }
        finally { Busy.IsActive = false; }
    }

    private void SetSection(string key, string title, List<BaseItemDto> items, bool landscape, bool play, int order, BaseItemDto? library = null)
    {
        if (_sections.TryGetValue(key, out var existing))
        {
            existing.section.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            // Update in place to keep scroll positions and avoid image reloads.
            var old = existing.items.ToDictionary(i => i.Id);
            existing.items.Clear();
            foreach (var i in items)
            {
                if (old.TryGetValue(i.Id, out var vm)) { vm.Update(i); existing.items.Add(vm); }
                else existing.items.Add(new ItemViewModel(i, landscapeSeriesArt: landscape));
            }
            return;
        }
        if (items.Count == 0) return;

        var collection = new ObservableCollection<ItemViewModel>(items.Select(i => new ItemViewModel(i, landscapeSeriesArt: landscape)));
        var section = new StackPanel { Tag = order };
        var header = new Grid();
        header.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SectionHeaderStyle"] });
        if (library != null)
        {
            var more = new HyperlinkButton { Content = "See all", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
            more.Click += (_, _) => App.Window.Navigate(typeof(LibraryPage), LibraryArgs.ForLibrary(library));
            header.Children.Add(more);
        }
        section.Children.Add(header);
        var list = new ListView
        {
            Style = (Style)Application.Current.Resources["HorizontalRowListView"],
            ItemTemplate = (DataTemplate)Application.Current.Resources[landscape ? "LandscapeCardTemplate" : "PosterCardTemplate"],
            ItemsSource = collection,
        };
        list.ItemClick += play ? Navigator.OnPlayItemClick : Navigator.OnItemClick;
        Navigator.AttachContextMenu(list);
        section.Children.Add(list);

        // Insert in order after the greeting.
        int index = 1;
        while (index < Sections.Children.Count && Sections.Children[index] is FrameworkElement fe && fe.Tag is int o && o < order) index++;
        Sections.Children.Insert(index, section);
        _sections[key] = (section, collection);
    }
}
