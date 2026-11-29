using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class ItemPage : Page
{
    private BaseItemDto? _item;
    private BaseItemDto? _playTarget;
    private List<BaseItemDto> _seasons = [];
    private bool _seasonInit;
    private readonly ObservableCollection<ItemViewModel> _episodes = [];

    public ItemPage()
    {
        InitializeComponent();
        EpisodesList.ItemsSource = _episodes;
        Navigator.AttachContextMenu(EpisodesList);
        Navigator.AttachContextMenu(ChildrenList);
        Navigator.AttachContextMenu(SimilarList);
        Unloaded += (_, _) => { _backdropSurface?.Dispose(); _backdropSurface = null; _backdropUri = null; };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string id) return;
        await LoadAsync(id, e.NavigationMode == NavigationMode.Back);
        // Developer hook for automated screenshots: open the subtitle search dialog once.
        if (!_devSubsShown && Environment.GetEnvironmentVariable("WINFIN_DEV_SUBS") == "1" && _item?.IsPlayable == true)
        {
            _devSubsShown = true;
            Subtitles_Click(this, new RoutedEventArgs());
        }
    }

    private static bool _devSubsShown;

    private async Task LoadAsync(string id, bool refresh)
    {
        Busy.IsActive = _item == null;
        try
        {
            var item = await App.Client.GetItemAsync(id);
            _item = item;
            Render(item);
            await LoadRelatedAsync(item, refresh);
        }
        catch (Exception ex)
        {
            App.Window.ShowMessage("Couldn't load item", ex.Message, InfoBarSeverity.Error);
        }
        finally { Busy.IsActive = false; }
    }

    private void Render(BaseItemDto item)
    {
        SetBackdrop(App.Client.BackdropImage(item, 1920) ?? App.Client.LandscapeImage(item, 1920));

        var logo = App.Client.LogoImage(item, 800);
        Logo.Visibility = logo != null ? Visibility.Visible : Visibility.Collapsed;
        if (logo != null) Logo.Source = new BitmapImage(new Uri(logo)) { DecodePixelWidth = 440 };

        TitleText.Text = item.Name ?? "";
        TitleText.Visibility = logo != null && !item.IsEpisode ? Visibility.Collapsed : Visibility.Visible;
        TitleText.Style = (Style)Application.Current.Resources[item.IsEpisode ? "TitleTextBlockStyle" : "TitleLargeTextBlockStyle"];

        ParentLink.Visibility = Visibility.Collapsed;
        if (item.IsEpisode)
        {
            ParentLink.Content = $"{item.SeriesName} · {ItemViewModel.EpisodeCode(item)}";
            ParentLink.Tag = item.SeriesId;
            ParentLink.Visibility = Visibility.Visible;
        }
        else if (item.IsSeason)
        {
            ParentLink.Content = item.SeriesName;
            ParentLink.Tag = item.SeriesId;
            ParentLink.Visibility = Visibility.Visible;
        }

        var meta = new List<string>();
        if (item.IsSeries && item.ProductionYear is int y) meta.Add(new ItemViewModel(item).Subtitle);
        else if (item.PremiereDate is DateTime pd) meta.Add(item.IsEpisode ? pd.ToLocalTime().ToString("d") : pd.Year.ToString());
        else if (item.ProductionYear is int py) meta.Add(py.ToString());
        if (item.OfficialRating != null) meta.Add(item.OfficialRating);
        if (item.RunTime is TimeSpan rt && !item.IsSeries) meta.Add(ItemViewModel.FormatRuntime(rt));
        if (item.CommunityRating is float cr) meta.Add($"★ {cr:0.0}");
        if (item.CriticRating is float cri) meta.Add($"🍅 {cri:0}%");
        if (item.IsSeries && item.ChildCount is int seasons) meta.Add(seasons == 1 ? "1 season" : $"{seasons} seasons");
        if (item.RunTimeTicks is long total && item.UserData?.PlaybackPositionTicks is long pos && pos > 0)
            meta.Add(ItemViewModel.FormatRuntime(TimeSpan.FromTicks(total - pos)) + " left");
        if (item.RunTime is TimeSpan rt2 && !item.IsSeries && !item.IsSeason)
            meta.Add("Ends at " + DateTime.Now.Add(rt2 - TimeSpan.FromTicks(item.UserData?.PlaybackPositionTicks ?? 0)).ToShortTimeString());
        MetaText.Text = string.Join("   ·   ", meta);
        GenresText.Text = string.Join(", ", item.Genres ?? []);
        GenresText.Visibility = item.Genres?.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OverviewText.Text = item.Overview ?? "";
        TaglineText.Text = item.Taglines?.FirstOrDefault() ?? "";
        TaglineText.Visibility = TaglineText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        PlayedToggle.IsChecked = item.UserData?.Played == true;
        FavoriteToggle.IsChecked = item.UserData?.IsFavorite == true;
        SubtitlesButton.Visibility = item.IsPlayable ? Visibility.Visible : Visibility.Collapsed;

        _playTarget = item.IsPlayable ? item : null;
        UpdatePlayButton();

        RenderMediaInfo(item);

        var people = item.People?.Take(40).Select(p => new PersonViewModel(p)).ToList() ?? [];
        CastList.ItemsSource = people;
        CastSection.Visibility = people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePlayButton()
    {
        var t = _playTarget;
        long pos = t?.UserData?.PlaybackPositionTicks ?? 0;
        PlayButton.IsEnabled = t != null || _item?.IsSeries == true || _item?.IsSeason == true || _item?.Type == "BoxSet";
        RestartButton.Visibility = pos > 0 ? Visibility.Visible : Visibility.Collapsed;
        string suffix = t != null && t != _item && t.IsEpisode ? " " + ItemViewModel.EpisodeCode(t) : "";
        PlayText.Text = pos > 0 ? $"Resume{suffix} ({FormatTime(TimeSpan.FromTicks(pos))})" : $"Play{suffix}";
    }

    private static string FormatTime(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // ------------------------------------------------------------------ hero backdrop

    private SpriteVisual? _backdropVisual;
    private string? _backdropUri;
    private LoadedImageSurface? _backdropSurface;

    /// <summary>
    /// Shows the backdrop through a radial alpha mask anchored at the top right, so it fades out towards the
    /// title (bottom left) and into the page below. Text stays on the theme's own colors, which keeps it
    /// readable in light and dark mode. The image also scrolls a little slower than the page (parallax).
    /// </summary>
    private void SetBackdrop(string? uri)
    {
        if (uri == _backdropUri) return;
        _backdropUri = uri;
        var compositor = ElementCompositionPreview.GetElementVisual(BackdropHost).Compositor;
        if (_backdropVisual == null)
        {
            _backdropVisual = compositor.CreateSpriteVisual();
            _backdropVisual.Size = new Vector2((float)BackdropHost.ActualWidth, (float)BackdropHost.ActualHeight);
            ElementCompositionPreview.SetElementChildVisual(BackdropHost, _backdropVisual);

            var scroll = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(Scroller);
            var parallax = compositor.CreateExpressionAnimation("Vector3(0, -scroll.Translation.Y * 0.35, 0)");
            parallax.SetReferenceParameter("scroll", scroll);
            _backdropVisual.StartAnimation("Offset", parallax);
        }
        _backdropVisual.Opacity = 0;
        if (uri == null) { _backdropVisual.Brush = null; _backdropSurface?.Dispose(); _backdropSurface = null; return; }

        _backdropSurface?.Dispose();
        var surface = _backdropSurface = LoadedImageSurface.StartLoadFromUri(new Uri(uri));
        var image = compositor.CreateSurfaceBrush(surface);
        image.Stretch = CompositionStretch.UniformToFill;
        image.HorizontalAlignmentRatio = 0.5f;
        image.VerticalAlignmentRatio = 0.3f;

        var mask = compositor.CreateRadialGradientBrush();
        mask.MappingMode = CompositionMappingMode.Relative;
        // Fully transparent before it reaches the left and bottom edges, so no seam shows against the Mica.
        mask.EllipseCenter = new Vector2(0.75f, 0f);
        mask.EllipseRadius = new Vector2(0.8f, 1f);
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0f, Microsoft.UI.Colors.White));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.4f, Windows.UI.Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.7f, Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.95f, Microsoft.UI.Colors.Transparent));

        var masked = compositor.CreateMaskBrush();
        masked.Source = image;
        masked.Mask = mask;
        _backdropVisual.Brush = masked;

        surface.LoadCompleted += (s, e) =>
        {
            if (e.Status != LoadedImageSourceLoadStatus.Success || _backdropUri != uri || _backdropVisual == null) return;
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1f, 1f);
            fade.Duration = TimeSpan.FromMilliseconds(400);
            _backdropVisual.StartAnimation("Opacity", fade);
        };
    }

    private void BackdropHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_backdropVisual != null) _backdropVisual.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // A tall, immersive hero on big windows, but the overview and episodes still start above the fold.
        Hero.MinHeight = Math.Clamp(e.NewSize.Height * 0.58, 380, 620);
    }

    private async Task LoadRelatedAsync(BaseItemDto item, bool refresh)
    {
        EpisodesSection.Visibility = Visibility.Collapsed;
        ChildrenSection.Visibility = Visibility.Collapsed;
        SimilarSection.Visibility = Visibility.Collapsed;

        if (item.IsSeries)
        {
            var seasonsTask = App.Client.GetSeasonsAsync(item.Id);
            var nextUpTask = App.Client.GetNextUpAsync(1, item.Id);
            await Task.WhenAll(seasonsTask, nextUpTask);
            _seasons = seasonsTask.Result.Items;
            var nextUp = nextUpTask.Result.Items.FirstOrDefault();
            _playTarget = nextUp;
            UpdatePlayButton();
            string? selectSeason = nextUp?.SeasonId ?? _seasons.FirstOrDefault(s => s.UserData?.Played != true)?.Id ?? _seasons.FirstOrDefault()?.Id;
            await ShowSeasonsAsync(selectSeason);
            _ = LoadSimilarAsync(item);
        }
        else if (item.IsSeason && item.SeriesId != null)
        {
            _seasons = (await App.Client.GetSeasonsAsync(item.SeriesId)).Items;
            await ShowSeasonsAsync(item.Id);
            _playTarget = _episodes.Select(e => e.Item).FirstOrDefault(e => e.UserData?.Played != true) ?? _episodes.FirstOrDefault()?.Item;
            UpdatePlayButton();
        }
        else if (item.IsEpisode && item.SeriesId != null)
        {
            _seasons = (await App.Client.GetSeasonsAsync(item.SeriesId)).Items;
            await ShowSeasonsAsync(item.SeasonId);
            EpisodesHeader.Text = "More episodes";
        }
        else if (item.Type == "BoxSet" || item.IsFolder)
        {
            var children = await App.Client.GetItemsAsync(new JellyfinClient.ItemQuery { ParentId = item.Id, Recursive = false, SortBy = "PremiereDate,ProductionYear,SortName", Limit = 200 });
            ChildrenList.ItemsSource = children.Items.Select(i => new ItemViewModel(i)).ToList();
            ChildrenHeader.Text = item.Type == "BoxSet" ? "In this collection" : "Items";
            ChildrenSection.Visibility = children.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _playTarget = children.Items.FirstOrDefault(i => i.IsPlayable && i.UserData?.Played != true) ?? children.Items.FirstOrDefault(i => i.IsPlayable);
            UpdatePlayButton();
        }
        else if (item.IsMovie)
        {
            _ = LoadSimilarAsync(item);
        }
    }

    private async Task LoadSimilarAsync(BaseItemDto item)
    {
        try
        {
            var similar = await App.Client.GetSimilarAsync(item.Id, 16);
            SimilarList.ItemsSource = similar.Items.Select(i => new ItemViewModel(i)).ToList();
            SimilarSection.Visibility = similar.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }
    }

    private async Task ShowSeasonsAsync(string? selectSeasonId)
    {
        _seasonInit = true;
        SeasonBox.Items.Clear();
        foreach (var s in _seasons)
        {
            var label = s.Name ?? $"Season {s.IndexNumber}";
            if (s.UserData?.UnplayedItemCount is int u && u > 0) label += $"  ({u} unwatched)";
            SeasonBox.Items.Add(new ComboBoxItem { Content = label, Tag = s.Id });
        }
        int idx = Math.Max(0, _seasons.FindIndex(s => s.Id == selectSeasonId));
        SeasonBox.SelectedIndex = _seasons.Count > 0 ? idx : -1;
        SeasonBox.Visibility = _seasons.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _seasonInit = false;
        EpisodesSection.Visibility = Visibility.Visible;
        EpisodesHeader.Text = "Episodes";
        await LoadEpisodesAsync(_seasons.Count > 0 ? _seasons[idx].Id : null);
    }

    private async void SeasonBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_seasonInit || SeasonBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        await LoadEpisodesAsync(id);
    }

    private async Task LoadEpisodesAsync(string? seasonId)
    {
        if (_item == null) return;
        string seriesId = _item.IsSeries ? _item.Id : _item.SeriesId!;
        try
        {
            var eps = await App.Client.GetEpisodesAsync(seriesId, seasonId);
            _episodes.Clear();
            foreach (var ep in eps.Items) _episodes.Add(new ItemViewModel(ep));
            if (_item.IsEpisode)
            {
                int idx = eps.Items.FindIndex(x => x.Id == _item.Id);
                if (idx >= 0) EpisodesList.ScrollIntoView(_episodes[idx]);
            }
        }
        catch (Exception ex) { App.Window.ShowMessage("Couldn't load episodes", ex.Message, InfoBarSeverity.Error); }
    }

    private void RenderMediaInfo(BaseItemDto item)
    {
        MediaInfoPanel.Children.Clear();
        var src = item.MediaSources?.FirstOrDefault();
        MediaInfo.Visibility = src != null ? Visibility.Visible : Visibility.Collapsed;
        if (src == null) return;

        void Line(string header, IEnumerable<string> lines)
        {
            var list = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            if (list.Count == 0) return;
            var sp = new StackPanel { Spacing = 2 };
            sp.Children.Add(new TextBlock { Text = header, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            foreach (var l in list) sp.Children.Add(new TextBlock { Text = l, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Opacity = 0.75 });
            MediaInfoPanel.Children.Add(sp);
        }

        var fileInfo = new List<string>();
        if (src.Path != null) fileInfo.Add(Path.GetFileName(src.Path.Replace('\\', '/')));
        var fi = new List<string>();
        if (src.Container != null) fi.Add(src.Container.ToUpperInvariant());
        if (src.Size is long size) fi.Add($"{size / 1024d / 1024 / 1024:0.00} GB");
        if (src.Bitrate is int br) fi.Add($"{br / 1_000_000d:0.0} Mbps");
        fileInfo.Add(string.Join(" · ", fi));
        Line("File", fileInfo);
        if ((item.MediaSources?.Count ?? 0) > 1) Line("Versions", item.MediaSources!.Select(m => m.Name ?? m.Id ?? ""));
        Line("Video", src.MediaStreams.Where(s => s.Type == "Video").Select(s => s.DisplayTitle ?? $"{s.Codec} {s.Width}x{s.Height}"));
        Line("Audio", src.MediaStreams.Where(s => s.Type == "Audio").Select(s => s.DisplayTitle ?? $"{s.Language} {s.Codec}"));
        Line("Subtitles", src.MediaStreams.Where(s => s.Type == "Subtitle").Select(s => (s.DisplayTitle ?? $"{s.Language} {s.Codec}") + (s.IsExternal ? " (external)" : "")));
    }

    // ------------------------------------------------------------------ actions

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_playTarget != null) Navigator.Play(_playTarget);
        else if (_item != null && (_item.IsSeries || _item.IsSeason)) await Navigator.PlaySeriesAsync(_item);
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_playTarget != null) Navigator.Play(_playTarget, fromStart: true);
    }

    private async void Played_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        try
        {
            _item.UserData = await App.Client.SetPlayedAsync(_item.Id, PlayedToggle.IsChecked == true);
            if (_item.IsSeries || _item.IsSeason) await LoadAsync(_item.Id, true);
        }
        catch (Exception ex) { PlayedToggle.IsChecked = !PlayedToggle.IsChecked; App.Window.ShowMessage("Failed", ex.Message, InfoBarSeverity.Error); }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        try { _item.UserData = await App.Client.SetFavoriteAsync(_item.Id, FavoriteToggle.IsChecked == true); }
        catch (Exception ex) { FavoriteToggle.IsChecked = !FavoriteToggle.IsChecked; App.Window.ShowMessage("Failed", ex.Message, InfoBarSeverity.Error); }
    }

    private async void Subtitles_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        var dialog = new SubtitleSearchDialog(_item, null, null) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (dialog.Result != null) await LoadAsync(_item.Id, true);
    }

    private void ParentLink_Click(object sender, RoutedEventArgs e)
    {
        if (ParentLink.Tag is string id) App.Window.Navigate(typeof(ItemPage), id);
    }

    private void Episode_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ItemViewModel vm) Navigator.Play(vm.Item);
    }

    private void Child_Click(object sender, ItemClickEventArgs e) => Navigator.OnItemClick(sender, e);

    private void Person_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PersonViewModel p && p.Person.Id != null)
            App.Window.Navigate(typeof(LibraryPage), new LibraryArgs { PersonId = p.Person.Id, Title = p.Name });
    }
}
