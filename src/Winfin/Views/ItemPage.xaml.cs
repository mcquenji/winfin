using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Automation;
using Winfin.Core;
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
        CastSection.Children.Insert(0, Shelf.Header("Cast & crew", CastList));
        SimilarSection.Children.Insert(0, Shelf.Header("More like this", SimilarList));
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

    private string? _id;

    private async Task LoadAsync(string id, bool refresh)
    {
        _id = id;
        Busy.IsActive = _item == null;
        ErrorState.Visibility = Visibility.Collapsed;
        try
        {
            var item = await App.Client.GetItemAsync(id);
            _item = item;
            Render(item);
            PageContent.Opacity = 1;
            await LoadRelatedAsync(item, refresh);
        }
        catch (Exception ex)
        {
            if (_item == null)
            {
                // Nothing to show: replace the page with an explanation instead of an empty hero with live buttons.
                PageContent.Opacity = 0;
                PageContent.IsHitTestVisible = false;
                ErrorText.Text = ex is JellyfinException { Status: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest }
                    ? "It may have been removed from the server."
                    : "Check your connection to the server and try again.";
                ErrorState.Visibility = Visibility.Visible;
            }
            else App.Window.ShowMessage("Couldn't refresh this title", ex.Message, InfoBarSeverity.Error);
        }
        finally { Busy.IsActive = false; }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_id == null) return;
        PageContent.IsHitTestVisible = true;
        await LoadAsync(_id, true);
    }

    private void GoBack_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Window.GoBack()) App.Window.Navigate(typeof(HomePage));
    }

    private void Render(BaseItemDto item)
    {
        // Episodes lead with their own still; everything else with the backdrop.
        SetBackdrop(item.IsEpisode
            ? App.Client.LandscapeImage(item, 1920) ?? App.Client.BackdropImage(item, 1920)
            : App.Client.BackdropImage(item, 1920) ?? App.Client.LandscapeImage(item, 1920));

        // The logo replaces the title only once it has actually loaded (see Logo_ImageOpened); the title stays
        // visible if there is no logo or it fails. Episodes skip the series logo: the episode title comes first.
        var logo = item.IsEpisode ? null : App.Client.LogoImage(item, 800);
        if (logo != _logoUri || logo == null)
        {
            _logoUri = logo;
            Logo.Visibility = Visibility.Collapsed;
            TitleText.Visibility = Visibility.Visible;
            Logo.Source = logo != null ? new BitmapImage(new Uri(logo)) { DecodePixelWidth = 440 } : null;
        }
        AutomationProperties.SetName(Logo, item.Name ?? "");

        TitleText.Text = item.Name ?? "";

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
        OverviewText.MaxLines = 4;
        OverviewMore.Content = "Show more";
        OverviewMore.Visibility = Visibility.Collapsed;
        TaglineText.Text = item.Taglines?.FirstOrDefault() ?? "";
        TaglineText.Visibility = TaglineText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        PlayedToggle.IsChecked = item.UserData?.Played == true;
        FavoriteToggle.IsChecked = item.UserData?.IsFavorite == true;
        UpdateToggleLabels();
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

    private void UpdateToggleLabels()
    {
        bool played = PlayedToggle.IsChecked == true, fav = FavoriteToggle.IsChecked == true;
        ToolTipService.SetToolTip(PlayedToggle, played ? "Watched. Click to mark as unwatched" : "Mark as watched");
        AutomationProperties.SetName(PlayedToggle, played ? "Watched" : "Mark as watched");
        ToolTipService.SetToolTip(FavoriteToggle, fav ? "Remove from favorites" : "Add to favorites");
        AutomationProperties.SetName(FavoriteToggle, fav ? "Favorite" : "Add to favorites");
        FavoriteGlyph.Glyph = fav ? "\uEB52" : "\uEB51";
    }

    private string? _logoUri;

    private void Logo_ImageOpened(object sender, RoutedEventArgs e)
    {
        if (_logoUri == null) return;
        Logo.Visibility = Visibility.Visible;
        TitleText.Visibility = Visibility.Collapsed;
    }

    private void Logo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        Logo.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
    }

    private void OverviewText_IsTextTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args)
    {
        if (OverviewText.MaxLines != 0) OverviewMore.Visibility = OverviewText.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OverviewMore_Click(object sender, RoutedEventArgs e)
    {
        bool expand = OverviewText.MaxLines != 0;
        OverviewText.MaxLines = expand ? 0 : 4;
        OverviewMore.Content = expand ? "Show less" : "Show more";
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
        // Episodes get a shorter hero so the season's other episodes come into view sooner.
        Hero.MinHeight = _item?.IsEpisode == true ? Math.Clamp(e.NewSize.Height * 0.42, 320, 480) : Math.Clamp(e.NewSize.Height * 0.58, 380, 620);
    }

    private async Task LoadRelatedAsync(BaseItemDto item, bool refresh)
    {
        EpisodesSection.Visibility = Visibility.Collapsed;
        ChildrenSection.Visibility = Visibility.Collapsed;
        SimilarSection.Visibility = Visibility.Collapsed;

        if (item.IsSeries)
        {
            var seasonsTask = App.Client.GetSeasonsAsync(item.Id);
            var nextUpTask = Navigator.NextEpisodeAsync(item.Id);
            await Task.WhenAll(seasonsTask, nextUpTask);
            _seasons = seasonsTask.Result.Items;
            var nextUp = nextUpTask.Result;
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
        }
        else if (item.Type == "BoxSet" || item.IsFolder)
        {
            var children = await App.Client.GetItemsAsync(new JellyfinClient.ItemQuery { ParentId = item.Id, Recursive = false, SortBy = "PremiereDate,ProductionYear,SortName", Limit = 200 });
            ChildrenList.ItemsSource = children.Items.Select(i => new ItemViewModel(i)).ToList();
            if (ChildrenSection.Children.Count > 1) ChildrenSection.Children.RemoveAt(0);
            ChildrenSection.Children.Insert(0, Shelf.Header(item.Type == "BoxSet" ? "In this collection" : "Items", ChildrenList));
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
        // A single season still says which season this is.
        SeasonLabel.Text = _seasons.Count == 1 ? _seasons[0].Name ?? "Season 1" : "";
        SeasonLabel.Visibility = _seasons.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        _seasonInit = false;
        EpisodesSection.Visibility = Visibility.Visible;
        EpisodesHeader.Text = _item?.IsEpisode == true ? "Episodes in this season" : "Episodes";
        Hero.MinHeight = _item?.IsEpisode == true ? Math.Clamp(ActualHeight * 0.42, 320, 480) : Math.Clamp(ActualHeight * 0.58, 380, 620);
        await LoadEpisodesAsync(_seasons.Count > 0 ? _seasons[idx].Id : null);
    }

    private async void SeasonBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_seasonInit || SeasonBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        await LoadEpisodesAsync(id);
    }

    private int _episodesVersion;
    private string? _episodesSeasonId;

    private async Task LoadEpisodesAsync(string? seasonId)
    {
        if (_item == null) return;
        string seriesId = _item.IsSeries ? _item.Id : _item.SeriesId!;
        int version = ++_episodesVersion;
        _episodesSeasonId = seasonId;
        _episodes.Clear();
        EpisodesMessage.Visibility = Visibility.Collapsed;
        EpisodesBusy.IsActive = true;
        try
        {
            var eps = await App.Client.GetEpisodesAsync(seriesId, seasonId);
            if (version != _episodesVersion) return; // a newer season was picked meanwhile
            foreach (var ep in eps.Items) _episodes.Add(new ItemViewModel(ep) { IsCurrent = _item.IsEpisode && ep.Id == _item.Id });
            if (eps.Items.Count == 0)
            {
                EpisodesMessageText.Text = "No episodes in this season yet.";
                EpisodesRetry.Visibility = Visibility.Collapsed;
                EpisodesMessage.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            if (version != _episodesVersion) return;
            Log.Warn("Loading episodes failed: " + ex.Message);
            EpisodesMessageText.Text = "Couldn't load the episodes.";
            EpisodesRetry.Visibility = Visibility.Visible;
            EpisodesMessage.Visibility = Visibility.Visible;
        }
        finally { if (version == _episodesVersion) EpisodesBusy.IsActive = false; }
    }

    private async void EpisodesRetry_Click(object sender, RoutedEventArgs e) => await LoadEpisodesAsync(_episodesSeasonId);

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
            UpdateToggleLabels();
            _item.UserData = await App.Client.SetPlayedAsync(_item.Id, PlayedToggle.IsChecked == true);
            if (_item.IsSeries || _item.IsSeason) await LoadAsync(_item.Id, true);
            else if (_episodes.FirstOrDefault(v => v.Id == _item.Id) is ItemViewModel row) row.UpdateUserData(_item.UserData);
        }
        catch (Exception ex) { PlayedToggle.IsChecked = !PlayedToggle.IsChecked; UpdateToggleLabels(); App.Window.ShowMessage("Couldn't update watched state", ex.Message, InfoBarSeverity.Error); }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        UpdateToggleLabels();
        try { _item.UserData = await App.Client.SetFavoriteAsync(_item.Id, FavoriteToggle.IsChecked == true); }
        catch (Exception ex) { FavoriteToggle.IsChecked = !FavoriteToggle.IsChecked; UpdateToggleLabels(); App.Window.ShowMessage("Couldn't update favorites", ex.Message, InfoBarSeverity.Error); }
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
        // The row opens the episode; the play button on its thumbnail starts it.
        if (e.ClickedItem is ItemViewModel vm && !vm.IsCurrent) Navigator.OpenItem(vm.Item);
    }

    private void Child_Click(object sender, ItemClickEventArgs e) => Navigator.OnItemClick(sender, e);

    private void Person_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PersonViewModel p && p.Person.Id != null)
            App.Window.Navigate(typeof(LibraryPage), new LibraryArgs { PersonId = p.Person.Id, Title = p.Name });
    }
}
