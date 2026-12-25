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
        Unloaded += (_, _) =>
        {
            _backdropSurface?.Dispose();
            _backdropSurface = null;
            _backdropUri = null;
            App.Window.PlaybackReported -= OnPlaybackReported;
        };
        // The player covers the shell without navigating it (this page only sees Unloaded/Loaded): bring the
        // backdrop back, and refresh the resume point / watched state once the server has the new position.
        Loaded += (_, _) =>
        {
            App.Window.PlaybackReported += OnPlaybackReported;
            if (_item == null) return;
            if (_seenPlayback != App.Window.PlaybackVersion) OnPlaybackReported();
            else if (_backdropUri == null) RenderBackdrop(_item);
        };
    }

    private int _seenPlayback;

    private void OnPlaybackReported()
    {
        if (_id != null && _item != null) _ = LoadAsync(_id, true);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not ItemArgs args) return;
        _collectionId = args.CollectionId;
        await LoadAsync(args.Id, e.NavigationMode == NavigationMode.Back);
        // Developer hook for automated screenshots: open the subtitle search dialog once.
        if (!_devSubsShown && Environment.GetEnvironmentVariable("WINFIN_DEV_SUBS") == "1" && _item?.IsPlayable == true)
        {
            _devSubsShown = true;
            Subtitles_Click(this, new RoutedEventArgs());
        }
    }

    private static bool _devSubsShown;

    private string? _id;
    /// <summary>The collection this page was opened from: playing from here continues through it.</summary>
    private string? _collectionId;

    private async Task LoadAsync(string id, bool refresh)
    {
        _id = id;
        _seenPlayback = App.Window.PlaybackVersion;
        Busy.IsActive = _item == null;
        ErrorState.Visibility = Visibility.Collapsed;
        try
        {
            var item = await App.Client.GetItemAsync(id);
            _item = item;
            Render(item);
            PageContent.Opacity = 1;
            await LoadRelatedAsync(item, refresh);
            App.DevReady("item");
        }
        catch (Exception ex)
        {
            if (_item == null)
            {
                // Nothing to show: replace the page with an explanation instead of an empty hero with live buttons.
                PageContent.Opacity = 0;
                PageContent.IsHitTestVisible = false;
                // Only a definite "not found" means the title is gone; anything else might work on retry.
                bool gone = ex is JellyfinException { Status: System.Net.HttpStatusCode.NotFound };
                ErrorTitle.Text = gone ? "This title is no longer available" : "Couldn't load this title";
                ErrorText.Text = gone ? "It was removed from your Jellyfin server or moved to another library."
                                      : "Check your connection to the server and try again.";
                ErrorIcon.Glyph = gone ? "\uE8B2" : "\uE783";
                // A title that's gone can't be retried into existence: Go back is the only (and primary) action.
                ErrorRetry.Visibility = gone ? Visibility.Collapsed : Visibility.Visible;
                ErrorBack.Style = (Style)Application.Current.Resources[gone ? "AccentButtonStyle" : "DefaultButtonStyle"];
                ErrorState.Visibility = Visibility.Visible;
                App.DevReady("item-error");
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

    private void RenderBackdrop(BaseItemDto item)
    {
        // Episodes lead with their own still; everything else with the backdrop.
        // Artwork is decoration: a composition failure must never take the rest of the page with it.
        try
        {
            SetBackdrop(item.IsEpisode
                ? App.Client.LandscapeImage(item, 1920) ?? App.Client.BackdropImage(item, 1920)
                : App.Client.BackdropImage(item, 1920) ?? App.Client.LandscapeImage(item, 1920));
        }
        catch (Exception ex) { Log.Warn("Backdrop failed: " + ex.Message); }
    }

    private void Render(BaseItemDto item)
    {
        RenderBackdrop(item);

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
        ToolTipService.SetToolTip(Logo, item.Name);

        TitleText.Text = item.Name ?? "";

        ParentLink.Visibility = Visibility.Collapsed;
        if (item.IsEpisode)
        {
            ParentLink.Content = ParentLinkContent(item.SeriesName ?? "", ItemViewModel.EpisodeCode(item));
            ParentLink.Tag = item.SeriesId;
            ParentLink.Visibility = Visibility.Visible;
        }
        else if (item.IsSeason)
        {
            ParentLink.Content = ParentLinkContent(item.SeriesName ?? "", null);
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
        long resume = ItemViewModel.ResumeTicks(item);
        if (item.RunTimeTicks is long total && resume > 0)
            meta.Add(ItemViewModel.FormatRuntime(TimeSpan.FromTicks(total - resume)) + " left");
        if (item.RunTime is TimeSpan rt2 && !item.IsSeries && !item.IsSeason)
            meta.Add("Ends at " + DateTime.Now.Add(rt2 - TimeSpan.FromTicks(resume)).ToShortTimeString());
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

    private bool _playTargetLoading;

    private void UpdatePlayButton()
    {
        var t = _playTarget;
        long pos = t != null ? ItemViewModel.ResumeTicks(t) : 0;
        if (_playTargetLoading)
        {
            // Still working out which episode to continue with.
            PlayButton.IsEnabled = false;
            RestartButton.Visibility = Visibility.Collapsed;
            PlayText.Text = _item?.IsCollection == true ? "Finding your title…" : "Finding your episode…";
            AutomationProperties.SetName(PlayButton, PlayText.Text);
            return;
        }
        if (_nothingToPlay && t == null)
        {
            PlayButton.IsEnabled = false;
            RestartButton.Visibility = Visibility.Collapsed;
            PlayText.Text = _item?.IsCollection == true ? "Nothing to play yet" : "No episodes yet";
            PlayTargetText.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(PlayButton, PlayText.Text);
            return;
        }
        PlayButton.IsEnabled = t != null || _item?.IsSeries == true || _item?.IsSeason == true;
        RestartButton.Visibility = pos > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool other = t != null && t != _item;
        string code = other && t!.IsEpisode && _item?.IsCollection != true ? " " + ItemViewModel.EpisodeCode(t!) : "";
        PlayText.Text = pos > 0 ? $"Resume{code}" : $"Play{code}";
        // Which episode or title, and where it picks up, spelled out next to the button.
        if (other)
        {
            var left = t!.RunTimeTicks is long total && pos > 0 ? $" · {ItemViewModel.FormatRuntime(TimeSpan.FromTicks(total - pos))} left" : "";
            PlayTargetText.Text = $"{(_item?.IsCollection == true && t.IsEpisode ? $"{t.SeriesName} {ItemViewModel.EpisodeCode(t)} · {t.Name}" : t.Name)}{left}";
            PlayTargetText.Visibility = Visibility.Visible;
        }
        else PlayTargetText.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(PlayButton, other ? $"{PlayText.Text}, {PlayTargetText.Text}" : pos > 0 ? $"Resume from {FormatTime(TimeSpan.FromTicks(pos))}" : PlayText.Text);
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
        // Anchored further right and fading sooner than a plain vignette: the artwork is thin behind the title,
        // metadata and synopsis (bottom left), so the text keeps its contrast whatever the image looks like.
        mask.EllipseCenter = new Vector2(0.8f, 0f);
        mask.EllipseRadius = new Vector2(0.75f, 1.05f);
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0f, Microsoft.UI.Colors.White));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.35f, Windows.UI.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.6f, Windows.UI.Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.8f, Windows.UI.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
        mask.ColorStops.Add(compositor.CreateColorGradientStop(0.9f, Microsoft.UI.Colors.Transparent));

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
        Hero.MinHeight = HeroHeight(e.NewSize.Height);
    }

    /// <summary>Movies get the tallest hero; series and episodes less, so their episode list starts sooner.</summary>
    private double HeroHeight(double pageHeight) => _item switch
    {
        { IsEpisode: true } => Math.Clamp(pageHeight * 0.42, 320, 480),
        { IsSeries: true } or { IsSeason: true } => Math.Clamp(pageHeight * 0.5, 360, 540),
        _ => Math.Clamp(pageHeight * 0.58, 380, 620),
    };

    /// <summary>"Series name ›" in primary text (readable on any artwork) with the episode code beside it.</summary>
    private static StackPanel ParentLinkContent(string series, string? code)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(new TextBlock { Text = series, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] });
        sp.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 11, Margin = new Thickness(-2, 2, 0, 0), Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] });
        if (!string.IsNullOrEmpty(code))
            sp.Children.Add(new TextBlock { Text = code, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        return sp;
    }

    private async Task LoadRelatedAsync(BaseItemDto item, bool refresh)
    {
        EpisodesSection.Visibility = Visibility.Collapsed;
        ChildrenSection.Visibility = Visibility.Collapsed;
        SimilarSection.Visibility = Visibility.Collapsed;

        if (item.IsSeries)
        {
            // The play target, the season list and the episodes load independently: a slow or failed "next up"
            // never holds back the episode browser, and vice versa.
            var nextUpTask = Navigator.NextEpisodeAsync(item.Id);
            _playTargetLoading = true;
            UpdatePlayButton();
            _ = ResolvePlayTargetAsync(nextUpTask, item);
            _ = LoadCollectionsAsync(item);
            _ = LoadSimilarAsync(item);
            if (!await LoadSeasonsAsync(item.Id)) return;
            // Open the season of the episode to continue with, if that's known quickly.
            await Task.WhenAny(nextUpTask, Task.Delay(1500));
            var nextUp = nextUpTask.IsCompletedSuccessfully ? nextUpTask.Result : null;
            string? selectSeason = nextUp?.SeasonId ?? _seasons.FirstOrDefault(s => s.UserData?.Played != true)?.Id ?? _seasons.FirstOrDefault()?.Id;
            await ShowSeasonsAsync(selectSeason);
        }
        else if (item.IsSeason && item.SeriesId != null)
        {
            ShowEpisodesSection();
            _ = FillSeasonsAsync(item.SeriesId, item.Id);
            await LoadEpisodesAsync(item.Id);
            _playTarget = _episodes.Select(e => e.Item).FirstOrDefault(e => e.UserData?.Played != true) ?? _episodes.FirstOrDefault()?.Item;
            UpdatePlayButton();
        }
        else if (item.IsEpisode && item.SeriesId != null)
        {
            // The episode already knows its season: list it right away, the season picker fills in alongside.
            ShowEpisodesSection();
            _ = FillSeasonsAsync(item.SeriesId, item.SeasonId);
            await LoadEpisodesAsync(item.SeasonId);
        }
        else if (item.IsCollection || item.IsFolder)
        {
            // Playing a title from here goes on through the collection.
            string? collectionId = item.IsCollection ? item.Id : null;
            _playTargetLoading = item.IsCollection;
            UpdatePlayButton();
            List<BaseItemDto> children;
            try { children = await App.Client.GetCollectionItemsAsync(item.Id); }
            catch { _playTargetLoading = false; UpdatePlayButton(); throw; }
            ChildrenList.ItemsSource = children.Select(i => new ItemViewModel(i) { CollectionId = collectionId }).ToList();
            if (ChildrenSection.Children.Count > 1) ChildrenSection.Children.RemoveAt(0);
            ChildrenSection.Children.Insert(0, Shelf.Header(item.IsCollection ? "In this collection" : "Items", ChildrenList));
            ChildrenSection.Visibility = children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            try
            {
                _playTarget = await Navigator.PlayableInCollectionAsync(children);
                _nothingToPlay = _playTarget == null;
            }
            catch (Exception ex) { Log.Warn("Finding what to play in the collection failed: " + ex.Message); }
            _playTargetLoading = false;
            UpdatePlayButton();
        }
        else if (item.IsMovie)
        {
            _ = LoadCollectionsAsync(item);
            _ = LoadSimilarAsync(item);
        }
    }

    /// <summary>
    /// "More in [collection]" for each collection this title belongs to: its other titles, and "See all" for the
    /// collection's own page.
    /// </summary>
    private async Task LoadCollectionsAsync(BaseItemDto item)
    {
        try
        {
            var collections = await App.Client.GetCollectionsOfAsync(item.Id);
            var loaded = await Task.WhenAll(collections.Take(4).Select(async c => (collection: c, titles: await App.Client.GetCollectionItemsAsync(c.Id))));
            if (_item?.Id != item.Id) return;
            CollectionsSection.Children.Clear();
            foreach (var (collection, titles) in loaded)
            {
                var others = titles.Where(t => t.Id != item.Id).Select(t => new ItemViewModel(t) { CollectionId = collection.Id }).ToList();
                if (others.Count == 0) continue;
                string title = $"More in {collection.Name}";
                var list = new ListView
                {
                    Style = (Style)Application.Current.Resources["HorizontalRowListView"],
                    ItemTemplate = (DataTemplate)Application.Current.Resources["PosterCardTemplate"],
                    ItemsSource = others,
                };
                AutomationProperties.SetName(list, title);
                list.ItemClick += Navigator.OnItemClick;
                Navigator.AttachContextMenu(list);
                CollectionsSection.Children.Add(Shelf.Header(title, list, () => Navigator.OpenItem(collection)));
                CollectionsSection.Children.Add(list);
            }
        }
        catch (Exception ex) { Log.Warn("Loading the title's collections failed: " + ex.Message); }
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

    private bool _nothingToPlay;

    private async Task ResolvePlayTargetAsync(Task<BaseItemDto?> nextUpTask, BaseItemDto series)
    {
        try { _playTarget = await nextUpTask; }
        catch (Exception ex) { Log.Warn("Next up failed: " + ex.Message); _playTarget = null; }
        if (_playTarget == null)
        {
            // Nothing in progress or up next (new or finished show): start at the first unwatched episode, so the
            // button can say which one, or say there is nothing to play.
            try
            {
                var eps = (await App.Client.GetEpisodesAsync(series.Id)).Items;
                _playTarget = eps.FirstOrDefault(e => e.UserData?.Played != true) ?? eps.FirstOrDefault();
                _nothingToPlay = eps.Count == 0;
            }
            catch (Exception ex) { Log.Warn("Episode list for play target failed: " + ex.Message); }
        }
        if (_item?.Id != series.Id) return;
        _playTargetLoading = false;
        UpdatePlayButton();
    }

    /// <summary>Loads the season list; on failure the episode section shows a retry instead of disappearing.</summary>
    private async Task<bool> LoadSeasonsAsync(string seriesId)
    {
        ShowEpisodesSection();
        EpisodesBusy.IsActive = true;
        EpisodesMessage.Visibility = Visibility.Collapsed;
        try
        {
            _seasons = (await App.Client.GetSeasonsAsync(seriesId)).Items;
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Loading seasons failed: " + ex.Message);
            EpisodesBusy.IsActive = false;
            EpisodesMessageText.Text = "Couldn't load the seasons.";
            EpisodesRetry.Visibility = Visibility.Visible;
            EpisodesMessage.Visibility = Visibility.Visible;
            _episodesRetry = async () => { if (await LoadSeasonsAsync(seriesId)) await ShowSeasonsAsync(_playTarget?.SeasonId ?? _seasons.FirstOrDefault()?.Id); };
            App.DevReady("item");
            return false;
        }
    }

    /// <summary>Fills the season picker without reloading episodes (episode and season pages).</summary>
    private async Task FillSeasonsAsync(string seriesId, string? selectSeasonId)
    {
        try { _seasons = (await App.Client.GetSeasonsAsync(seriesId)).Items; }
        catch (Exception ex) { Log.Warn("Loading seasons failed: " + ex.Message); return; }
        FillSeasonPicker(selectSeasonId);
    }

    private void ShowEpisodesSection()
    {
        EpisodesSection.Visibility = Visibility.Visible;
        EpisodesHeader.Text = "Episodes";
        Hero.MinHeight = HeroHeight(ActualHeight);
    }

    private int FillSeasonPicker(string? selectSeasonId)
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
        return idx;
    }

    private Func<Task>? _episodesRetry;

    private async Task ShowSeasonsAsync(string? selectSeasonId)
    {
        int idx = FillSeasonPicker(selectSeasonId);
        ShowEpisodesSection();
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
        _episodesRetry = () => LoadEpisodesAsync(seasonId);
        _episodes.Clear();
        EpisodesMessage.Visibility = Visibility.Collapsed;
        EpisodesBusy.IsActive = true;
        try
        {
            var eps = await App.Client.GetEpisodesAsync(seriesId, seasonId);
            if (version != _episodesVersion) return; // a newer season was picked meanwhile
            foreach (var ep in eps.Items) _episodes.Add(new ItemViewModel(ep) { IsCurrent = _item.IsEpisode && ep.Id == _item.Id, CollectionId = _collectionId });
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
        finally
        {
            if (version == _episodesVersion) { EpisodesBusy.IsActive = false; App.DevReady("item"); }
        }
    }

    private async void EpisodesRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_episodesRetry != null) await _episodesRetry();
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

    private string? PlayCollectionId => _item?.IsCollection == true ? _item.Id : _collectionId;

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_playTarget != null) Navigator.Play(_playTarget, collectionId: PlayCollectionId);
        else if (_item != null && (_item.IsSeries || _item.IsSeason)) await Navigator.PlayAnyAsync(_item, _collectionId);
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_playTarget != null) Navigator.Play(_playTarget, fromStart: true, collectionId: PlayCollectionId);
    }

    private async void Played_Click(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        try
        {
            UpdateToggleLabels();
            _item.UserData = await App.Client.SetPlayedAsync(_item.Id, PlayedToggle.IsChecked == true);
            if (_item.IsSeries || _item.IsSeason || _item.IsCollection) await LoadAsync(_item.Id, true);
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
        if (ParentLink.Tag is string id) App.Window.Navigate(typeof(ItemPage), new ItemArgs(id, _collectionId));
    }

    private void Episode_Click(object sender, ItemClickEventArgs e)
    {
        // The row opens the episode; the play button on its thumbnail starts it.
        if (e.ClickedItem is not ItemViewModel vm) return;
        // The current episode's row is a "you are here" marker: it takes you back up to its details.
        if (vm.IsCurrent) Scroller.ChangeView(null, 0, null);
        else Navigator.OpenItem(vm.Item, vm.CollectionId);
    }

    private void Child_Click(object sender, ItemClickEventArgs e) => Navigator.OnItemClick(sender, e);

    private void Person_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PersonViewModel p && p.Person.Id != null)
            App.Window.Navigate(typeof(LibraryPage), new LibraryArgs { PersonId = p.Person.Id, Title = p.Name });
    }
}
