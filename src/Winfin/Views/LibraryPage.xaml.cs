using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

/// <summary>Observable collection that pages items from the server as the grid scrolls.</summary>
public sealed partial class IncrementalItems(Func<int, int, Task<ItemsResult>> fetch, Action<int>? totalChanged = null, Action<Exception>? failed = null)
    : ObservableCollection<ItemViewModel>, ISupportIncrementalLoading
{
    private int _total = -1;
    private bool _loading;
    private bool _failed;
    public bool HasMoreItems => !_failed && (_total < 0 || Count < _total);

    /// <summary>Lets the grid ask for more again after a failed page (the "Try again" button).</summary>
    public void ResetFailure() => _failed = false;

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        => LoadAsync().AsAsyncOperation();

    private async Task<LoadMoreItemsResult> LoadAsync()
    {
        if (_loading) return new LoadMoreItemsResult { Count = 0 };
        _loading = true;
        try
        {
            var res = await fetch(Count, 80);
            _total = res.TotalRecordCount;
            totalChanged?.Invoke(_total);
            foreach (var i in res.Items) Add(new ItemViewModel(i));
            if (res.Items.Count == 0) _total = Count;
            return new LoadMoreItemsResult { Count = (uint)res.Items.Count };
        }
        catch (Exception e)
        {
            _failed = true;
            failed?.Invoke(e);
            return new LoadMoreItemsResult { Count = 0 };
        }
        finally { _loading = false; }
    }
}

public sealed partial class LibraryPage : Page
{
    private LibraryArgs _args = new();
    private bool _initializing;

    public LibraryPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
        Navigator.AttachContextMenu(Grid);
        Grid.SizeChanged += (_, e) => UpdateCardWidth(e.NewSize.Width);
        Grid.ContainerContentChanging += Grid_ContainerContentChanging;
    }

    private double _cardWidth = 156;

    /// <summary>
    /// Posters grow a little (156–196 px) to use the row's spare width instead of leaving a ragged gap on the right,
    /// which also gives long titles more room.
    /// </summary>
    private void UpdateCardWidth(double gridWidth)
    {
        double avail = gridWidth - Grid.Padding.Right;
        if (avail <= 0) return;
        const double min = 156, max = 196, gap = 14;
        // Every cell is card + gap (the container's right margin), and the vertical scrollbar takes a strip on
        // the right, so whole cells must fit in what's left.
        avail -= 16;
        int cols = Math.Max(1, (int)(avail / (min + gap)));
        double w = Math.Clamp(Math.Floor(avail / cols) - gap - 1, min, max);
        if (Math.Abs(w - _cardWidth) < 0.5) return;
        _cardWidth = w;
        // The wrap grid sizes every cell from its first item, so give it the new cell size explicitly
        // (card + caption block + the container's 14/18 px margins).
        EnsureWrapSize();
        if (Grid.ItemsPanelRoot is Panel panel)
            foreach (var c in panel.Children.OfType<GridViewItem>()) ApplyCardWidth(c);
    }

    private void EnsureWrapSize()
    {
        if (Grid.ItemsPanelRoot is not ItemsWrapGrid wrap) return;
        double cellW = _cardWidth + 14, cellH = Math.Round(_cardWidth * 1.5) + 2 + 6 + 62 + 18;
        if (wrap.ItemWidth != cellW) wrap.ItemWidth = cellW;
        if (wrap.ItemHeight != cellH) wrap.ItemHeight = cellH;
    }

    private void ApplyCardWidth(GridViewItem container)
    {
        EnsureWrapSize();
        if (container.ContentTemplateRoot is not StackPanel card) return;
        card.Width = _cardWidth;
        if (card.Children.FirstOrDefault() is Microsoft.UI.Xaml.Controls.Grid art) art.Height = Math.Round(_cardWidth * 1.5);
    }

    private void Grid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not GridViewItem container) return;
        ApplyCardWidth(container);
        // Keyboard focus lands on the container: give it the full title too, not just pointer hover on the card.
        if (args.Item is ItemViewModel vm)
        {
            ToolTipService.SetToolTip(container, vm.Title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(container, vm.AccessibleName);
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.NavigationMode == NavigationMode.Back && ReferenceEquals(e.Parameter, _args) && Grid.ItemsSource != null) return;
        _args = e.Parameter as LibraryArgs ?? new LibraryArgs();
        TitleText.Text = _args.Title;
        _initializing = true;
        SortBox.SelectedIndex = _args.NewestFirst ? 1 : _args.CollectionType == "boxsets" || _args.PersonId != null ? 2 : 0;
        DescendingToggle.IsChecked = _args.PersonId != null || _args.NewestFirst;
        FilterBox.SelectedIndex = 0;
        FilterBox.Visibility = _args.IsFavorites ? Visibility.Collapsed : Visibility.Visible;
        GenreBox.Items.Clear();
        GenreBox.Items.Add(new ComboBoxItem { Content = "All genres", Tag = "" });
        GenreBox.SelectedIndex = 0;
        GenreBox.Visibility = _args.ParentId != null ? Visibility.Visible : Visibility.Collapsed;
        _initializing = false;
        UpdateDirectionLabel();
        Reload();

        if (_args.ParentId != null)
        {
            var args = _args;
            try
            {
                var genres = await App.Client.GetGenresAsync(args.ParentId);
                // This page is cached and reused: another library may have opened while the genres loaded.
                if (!ReferenceEquals(args, _args)) return;
                foreach (var g in genres.Items) GenreBox.Items.Add(new ComboBoxItem { Content = g.Name, Tag = g.Name });
            }
            catch { }
        }
    }

    private string? IncludeTypes => _args.IsFavorites ? "Movie,Series,Episode,BoxSet"
        : _args.PersonId != null ? "Movie,Series"
        : _args.CollectionType switch
        {
            "movies" => "Movie",
            "tvshows" => "Series",
            "boxsets" => "BoxSet",
            "musicvideos" => "MusicVideo",
            "homevideos" => "Video,Photo",
            _ => null,
        };

    private bool Recursive => _args.IsFavorites || _args.PersonId != null || _args.CollectionType is "movies" or "tvshows" or "boxsets" or "musicvideos";

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        UpdateDirectionLabel();
        if (!_initializing) Reload();
    }

    /// <summary>Names the current order in words that fit the sort field ("A to Z", "Newest first", ...).</summary>
    private void UpdateDirectionLabel()
    {
        if (DirectionText == null) return;
        bool desc = DescendingToggle.IsChecked == true;
        string tag = (SortBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "SortName";
        (string asc, string dsc) = tag switch
        {
            "SortName" => ("A to Z", "Z to A"),
            "DateCreated" or "DatePlayed" or "PremiereDate,ProductionYear,SortName" => ("Oldest first", "Newest first"),
            "CommunityRating,SortName" => ("Lowest first", "Highest first"),
            "Runtime,SortName" => ("Shortest first", "Longest first"),
            _ => ("Ascending", "Descending"),
        };
        DirectionText.Text = desc ? dsc : asc;
        DirectionIcon.Glyph = desc ? "\uE74B" : "\uE74A";
        DescendingToggle.IsEnabled = tag != "Random";
        var label = $"Order: {DirectionText.Text}. Click for {(desc ? asc : dsc)}";
        ToolTipService.SetToolTip(DescendingToggle, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DescendingToggle, label);
    }

    private void Reload()
    {
        string sort = (SortBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "SortName";
        bool desc = DescendingToggle.IsChecked == true;
        string? filter = _args.IsFavorites ? "IsFavorite" : (FilterBox.SelectedItem as ComboBoxItem)?.Tag as string;
        string? genre = (GenreBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (string.IsNullOrEmpty(filter)) filter = null;
        if (string.IsNullOrEmpty(genre)) genre = null;

        // Folders first when browsing non-media folders.
        if (!Recursive && sort == "SortName") sort = "IsFolder,SortName";

        Busy.IsActive = true;
        EmptyState.Visibility = Visibility.Collapsed;
        LoadError.IsOpen = false;
        bool filtered = filter != null && !_args.IsFavorites || genre != null;
        CountText.Text = "";
        HeaderClearFilters.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        // Each reload gets a generation; answers from an earlier filter/sort never touch the current view.
        int generation = ++_generation;
        bool Current() => generation == _generation;
        var args = _args;
        string? includeTypes = IncludeTypes;
        bool recursive = Recursive;
        IncrementalItems? items = null;
        items = new IncrementalItems(async (start, limit) =>
        {
            var res = await App.Client.GetItemsAsync(new JellyfinClient.ItemQuery
            {
                ParentId = args.IsFavorites || args.PersonId != null ? null : args.ParentId,
                IncludeItemTypes = includeTypes,
                Recursive = recursive,
                SortBy = sort,
                Descending = desc,
                StartIndex = start,
                Limit = limit,
                Filters = filter,
                Genres = genre,
                PersonIds = args.PersonId,
            });
            if (Current())
            {
                Busy.IsActive = false;
                LoadError.IsOpen = false;
            }
            return res;
        }, total =>
        {
            if (!Current()) return;
            App.DevReady("library");
            CountText.Text = total == 1 ? "1 item" : $"{total:N0} items";
            if (total == 0) ShowEmptyState(filtered);
            EmptyState.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        }, ex =>
        {
            if (!Current()) return;
            Busy.IsActive = false;
            Winfin.Core.Log.Warn("Library page failed: " + ex.Message);
            LoadError.Title = _items?.Count > 0 ? "Couldn't load more items" : "Couldn't load this library";
            LoadError.Message = "Check your connection to the server.";
            LoadError.IsOpen = true;
        });
        _items = items;
        Grid.ItemsSource = items;
    }

    private IncrementalItems? _items;
    private int _generation;

    private async void RetryLoad_Click(object sender, RoutedEventArgs e)
    {
        LoadError.IsOpen = false;
        if (_items == null || _items.Count == 0) { Reload(); return; }
        _items.ResetFailure();
        Busy.IsActive = false;
        await _items.LoadMoreItemsAsync(80);
    }

    private void ShowEmptyState(bool filtered)
    {
        ClearFiltersButton.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        if (filtered)
        {
            EmptyIcon.Glyph = ""; // filter
            EmptyTitle.Text = "No matches";
            EmptyBody.Text = "Nothing in this library matches the selected filters.";
        }
        else if (_args.IsFavorites)
        {
            EmptyIcon.Glyph = ""; // star
            EmptyTitle.Text = "No favorites yet";
            EmptyBody.Text = "Use the heart button on a movie, show or episode to keep it here.";
        }
        else
        {
            EmptyIcon.Glyph = ShellPage.GlyphFor(_args.CollectionType, _args.Title);
            EmptyTitle.Text = "Nothing here yet";
            EmptyBody.Text = "Items appear here once your Jellyfin server has scanned them.";
        }
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        FilterBox.SelectedIndex = 0;
        GenreBox.SelectedIndex = 0;
        _initializing = false;
        Reload();
    }

    private void Grid_ItemClick(object sender, ItemClickEventArgs e) => Navigator.OnItemClick(sender, e);

    /// <summary>Moves the filters under the sort controls when both don't fit on one line.</summary>
    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SortGroup.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FilterGroup.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bool wrap = SortGroup.DesiredSize.Width + Toolbar.ColumnSpacing + FilterGroup.DesiredSize.Width > e.NewSize.Width;
        Microsoft.UI.Xaml.Controls.Grid.SetRow(FilterGroup, wrap ? 1 : 0);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(FilterGroup, wrap ? 0 : 1);
        Microsoft.UI.Xaml.Controls.Grid.SetColumnSpan(FilterGroup, wrap ? 2 : 1);
    }
}
