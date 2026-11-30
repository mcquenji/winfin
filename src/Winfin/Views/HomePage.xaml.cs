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

    private int _seenPlayback;

    public HomePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
        // The player covers the shell without navigating it, so coming back from it doesn't reach OnNavigatedTo:
        // refresh "Continue watching" / "Next up" once the server has the new position.
        Loaded += (_, _) =>
        {
            App.Window.PlaybackReported += OnPlaybackReported;
            if (_seenPlayback != App.Window.PlaybackVersion) OnPlaybackReported();
        };
        Unloaded += (_, _) => App.Window.PlaybackReported -= OnPlaybackReported;
    }

    private void OnPlaybackReported() => _ = LoadAsync();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        Greeting.Text = "Home";
        // Refresh resume/next-up when coming back (e.g. after watching), but not on every tiny navigation.
        if (e.NavigationMode != NavigationMode.Back || DateTime.UtcNow - _loadedAt > TimeSpan.FromSeconds(5))
            await LoadAsync();
    }

    /// <summary>
    /// Every shelf loads on its own and appears as soon as it arrives; a shelf that fails shows an inline retry
    /// instead of holding back the rest of the page.
    /// </summary>
    private async Task LoadAsync()
    {
        _loadedAt = DateTime.UtcNow;
        _seenPlayback = App.Window.PlaybackVersion;
        HomeMessage.Visibility = Visibility.Collapsed;
        bool anyContent = _sections.Values.Any(s => s.section.Visibility == Visibility.Visible);
        Busy.IsActive = !anyContent;
        int failures = 0;

        async Task LoadShelf(string key, string title, Func<Task<List<BaseItemDto>>> load, bool landscape, bool play, int order, BaseItemDto? library = null)
        {
            try
            {
                SetSection(key, title, await load(), landscape, play, order, library);
                ClearFailure(key);
            }
            catch (Exception ex)
            {
                failures++;
                Log.Warn($"Home shelf {key} failed: {ex.Message}");
                ShowFailure(key, title, order);
            }
            finally
            {
                if (_sections.Values.Any(s => s.section.Visibility == Visibility.Visible)) Busy.IsActive = false;
            }
        }

        var shelves = new List<Task>
        {
            LoadShelf("resume", "Continue watching", async () => (await App.Client.GetResumeAsync(20)).Items, landscape: true, play: true, order: 0),
            LoadShelf("nextup", "Next up", async () => (await App.Client.GetNextUpAsync(20)).Items, landscape: true, play: true, order: 1),
        };
        List<BaseItemDto> views = [];
        try
        {
            views = (await App.Client.GetUserViewsAsync()).Items;
            ClearFailure("libraries");
        }
        catch (Exception ex)
        {
            // Without the library list there are no "recently added" shelves: say so instead of silently dropping them.
            failures++;
            Log.Warn("Home libraries failed: " + ex.Message);
            ShowFailure("libraries", "Recently added titles", 2);
        }
        int order = 2;
        foreach (var view in views.Where(v => v.CollectionType is "movies" or "tvshows" or "homevideos" or "musicvideos" or "boxsets" or null))
        {
            var v = view;
            shelves.Add(LoadShelf("latest:" + v.Id, $"Recently added in {v.Name}", () => App.Client.GetLatestAsync(v.Id, 20), landscape: false, play: false, order: order++, library: v));
        }
        await Task.WhenAll(shelves);
        Busy.IsActive = false;

        bool hasContent = _sections.Values.Any(s => s.section.Visibility == Visibility.Visible);
        if (!hasContent && _failures.Count == 0 && failures == 0)
        {
            HomeMessageIcon.Glyph = "\uE8B2";
            HomeMessageTitle.Text = "Nothing to watch yet";
            HomeMessageBody.Text = "Your libraries are empty. Titles show up here once your Jellyfin server has scanned your media.";
            HomeMessageRetry.Visibility = Visibility.Collapsed;
            HomeMessage.Visibility = Visibility.Visible;
        }
        else if (!hasContent)
        {
            // Nothing loaded at all: one clear recovery state instead of a column of per-shelf errors.
            foreach (var f in _failures.Values) f.Visibility = Visibility.Collapsed;
            HomeMessageIcon.Glyph = "\uE783";
            HomeMessageTitle.Text = "Couldn't reach your server";
            HomeMessageBody.Text = "Check that the server is running and this PC is online, then try again.";
            HomeMessageRetry.Visibility = Visibility.Visible;
            HomeMessage.Visibility = Visibility.Visible;
        }
        App.DevReady("home");
    }

    private readonly Dictionary<string, InfoBar> _failures = new();

    private void ShowFailure(string key, string title, int order)
    {
        if (_sections.TryGetValue(key, out var s) && s.section.Visibility == Visibility.Visible) return; // keep the stale shelf
        if (!_failures.TryGetValue(key, out var bar))
        {
            bar = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, Margin = new Thickness(0, 24, 0, 0), Tag = order };
            var retry = new Button { Content = "Try again" };
            retry.Click += async (_, _) => await LoadAsync();
            bar.ActionButton = retry;
            int index = 1;
            while (index < Sections.Children.Count && Sections.Children[index] is FrameworkElement fe && fe.Tag is int o && o < order) index++;
            Sections.Children.Insert(index, bar);
            _failures[key] = bar;
        }
        bar.Title = $"Couldn't load {title.ToLowerInvariant()}";
        bar.Message = "The server didn't respond.";
        bar.IsOpen = true;
        bar.Visibility = Visibility.Visible;
    }

    private void ClearFailure(string key)
    {
        if (_failures.Remove(key, out var bar)) Sections.Children.Remove(bar);
    }

    private async void HomeRetry_Click(object sender, RoutedEventArgs e) => await LoadAsync();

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
        var list = new ListView
        {
            Style = (Style)Application.Current.Resources["HorizontalRowListView"],
            ItemTemplate = (DataTemplate)Application.Current.Resources[play ? "PlayCardTemplate" : landscape ? "LandscapeCardTemplate" : "PosterCardTemplate"],
            ItemsSource = collection,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, title);
        // Play rows: the artwork button plays, the rest of the card opens details.
        list.ItemClick += Navigator.OnItemClick;
        Navigator.AttachContextMenu(list);
        // "See all" keeps the shelf's context: newest additions first.
        section.Children.Add(Shelf.Header(title, list, library != null ? () => App.Window.Navigate(typeof(LibraryPage), LibraryArgs.ForLibrary(library, newestFirst: true)) : null));
        section.Children.Add(list);

        // Insert in order after the greeting.
        int index = 1;
        while (index < Sections.Children.Count && Sections.Children[index] is FrameworkElement fe && fe.Tag is int o && o < order) index++;
        Sections.Children.Insert(index, section);
        _sections[key] = (section, collection);
    }
}
