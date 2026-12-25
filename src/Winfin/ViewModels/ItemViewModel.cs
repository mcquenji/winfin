using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Winfin.Jellyfin;

namespace Winfin.ViewModels;

/// <summary>Display wrapper around a Jellyfin item for cards/lists. Images decode at card size to keep memory low.</summary>
public sealed partial class ItemViewModel : ObservableObject
{
    public BaseItemDto Item { get; private set; }
    private readonly bool _landscapeSeriesArt;

    private readonly bool _episodeTitleFirst;

    /// <param name="episodeTitleFirst">Show an episode's own title as the card title (search results), not the series name.</param>
    public ItemViewModel(BaseItemDto item, bool landscapeSeriesArt = false, bool episodeTitleFirst = false)
    {
        Item = item;
        _landscapeSeriesArt = landscapeSeriesArt;
        _episodeTitleFirst = episodeTitleFirst;
    }

    public string Id => Item.Id;
    /// <summary>The collection this card is shown in: opening or playing it from here continues through that collection.</summary>
    public string? CollectionId { get; init; }
    public string Title => Item.IsEpisode && !_episodeTitleFirst ? Item.SeriesName ?? Item.Name ?? "" : Item.Name ?? "";

    /// <summary>Marks the episode that the current page is about (shown highlighted in "More episodes").</summary>
    public bool IsCurrent { get; init; }
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>The current episode's row is a compact "you are here" marker: its synopsis is already in the hero.</summary>
    public Visibility OverviewVisibility => IsCurrent || string.IsNullOrWhiteSpace(Item.Overview) ? Visibility.Collapsed : Visibility.Visible;
    public Brush? CurrentBackground => IsCurrent ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"] : null;

    public string AccessibleName
    {
        get
        {
            var parts = new List<string>();
            if (IsCurrent) parts.Add("Current episode");
            parts.Add(Title);
            if (Subtitle.Length > 0) parts.Add(Subtitle);
            if (ProgressVisibility == Visibility.Visible && RemainingText.Length > 0) parts.Add(RemainingText);
            else if (IsPlayed) parts.Add("watched");
            if (UnplayedTooltip.Length > 0) parts.Add(UnplayedTooltip);
            return string.Join(", ", parts);
        }
    }

    /// <summary>What a play card says to Narrator: the action, the episode's title and the time left.</summary>
    public string PlayAccessibleName
    {
        get
        {
            var parts = new List<string> { PlayTooltip };
            if (Item.IsEpisode && !string.IsNullOrEmpty(Item.Name)) parts.Add(Item.Name!);
            if (RemainingText.Length > 0) parts.Add(RemainingText);
            return string.Join(", ", parts);
        }
    }

    public string MoreName => $"More options for {(Item.IsEpisode ? $"{Item.SeriesName} {EpisodeCode(Item)}".Trim() : Title)}";

    public string PlayTooltip
    {
        get
        {
            var what = Item.IsEpisode ? $"{Item.SeriesName} {EpisodeCode(Item)}".Trim() : Item.Name ?? "";
            return (ResumeTicks(Item) > 0 ? "Resume " : "Play ") + what;
        }
    }

    public string Subtitle
    {
        get
        {
            if (Item.IsEpisode)
            {
                var code = EpisodeCode(Item);
                if (_episodeTitleFirst) return string.Join(" · ", new[] { Item.SeriesName, code }.Where(s => !string.IsNullOrEmpty(s)));
                return $"{code} · {Item.Name}";
            }
            if (Item.IsSeries)
            {
                if (Item.ProductionYear is int y)
                    return Item.EndDate is DateTime end && end.Year != y ? $"{y} – {end.Year}" : Item.Status == "Continuing" ? $"{y} – present" : y.ToString();
                return "";
            }
            if (Item.IsSeason) return Item.UserData?.UnplayedItemCount is int u && u > 0 ? $"{u} unwatched" : "";
            return Item.ProductionYear?.ToString() ?? "";
        }
    }

    /// <summary>What it is and the year or episode ("Movie · 2014"), for lists that mix all kinds of titles.</summary>
    public string KindSubtitle
    {
        get
        {
            var kind = Item.Type switch { "Movie" => "Movie", "Series" => "Show", "BoxSet" => "Collection", _ => "" };
            return string.Join(" · ", new[] { kind, Subtitle }.Where(s => s.Length > 0));
        }
    }

    /// <summary>Where playback actually resumes: nothing saved, or past 95 % (treated as finished), starts over.</summary>
    public static long ResumeTicks(BaseItemDto item)
    {
        long pos = item.UserData?.PlaybackPositionTicks ?? 0;
        if (pos <= 0 || item.RunTimeTicks is not long total || total <= 0) return Math.Max(0, pos);
        return pos > total * 0.95 ? 0 : pos;
    }

    public static string EpisodeCode(BaseItemDto i)
    {
        if (i.ParentIndexNumber is int s && i.IndexNumber is int e)
            return i.IndexNumberEnd is int ee ? $"S{s}:E{e}–{ee}" : $"S{s}:E{e}";
        return i.IndexNumber is int n ? $"E{n}" : "";
    }

    private ImageSource? _poster, _landscape;
    public ImageSource? Poster => _poster ??= Load(Item.IsEpisode && Item.SeriesId != null && Item.SeriesPrimaryImageTag != null
        ? App.Client.ImageUrl(Item.SeriesId, "Primary", Item.SeriesPrimaryImageTag, 320)
        : App.Client.PrimaryImage(Item, 320), 240);
    public ImageSource? Landscape => _landscape ??= Load(App.Client.LandscapeImage(Item, 560), 440);

    public static ImageSource? Load(string? url, int decodeWidth)
    {
        if (url == null) return null;
        return new BitmapImage(new Uri(url)) { DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };
    }

    public bool IsPlayed => Item.UserData?.Played == true;
    public bool IsFavorite => Item.UserData?.IsFavorite == true;
    public double Progress => Item.UserData?.PlayedPercentage ?? 0;
    public Visibility ProgressVisibility => Progress > 0 && Progress < 100 ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Star widths for the watched / remaining parts of the card progress bar.</summary>
    public GridLength ProgressDone => new(Math.Clamp(Progress, 0, 100), GridUnitType.Star);
    public GridLength ProgressLeft => new(100 - Math.Clamp(Progress, 0, 100), GridUnitType.Star);
    // A partly re-watched item shows its progress, not a "watched" check next to a half-full bar.
    public Visibility PlayedVisibility => IsPlayed && !(Item.IsSeries || Item.IsSeason) && ProgressVisibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    public string UnplayedBadge => (Item.IsSeries || Item.IsSeason) && Item.UserData?.UnplayedItemCount is int u && u > 0 ? (u > 99 ? "99+" : u.ToString()) : "";
    public Visibility UnplayedVisibility => UnplayedBadge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string UnplayedTooltip => (Item.IsSeries || Item.IsSeason) && Item.UserData?.UnplayedItemCount is int n && n > 0 ? (n == 1 ? "1 unwatched episode" : $"{n} unwatched episodes") : "";
    public Visibility WatchedSeriesVisibility => (Item.IsSeries || Item.IsSeason) && IsPlayed ? Visibility.Visible : Visibility.Collapsed;

    public string Overview => Item.Overview ?? "";
    public string RunTimeText => Item.RunTime is TimeSpan t ? FormatRuntime(t) : "";

    public string RemainingText
    {
        get
        {
            if (Item.RunTimeTicks is not long total) return "";
            var pos = ResumeTicks(Item);
            if (pos <= 0) return FormatRuntime(TimeSpan.FromTicks(total));
            return FormatRuntime(TimeSpan.FromTicks(Math.Max(0, total - pos))) + " left";
        }
    }

    public static string FormatRuntime(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min";

    public void Update(BaseItemDto item)
    {
        Item = item;
        OnPropertyChanged(string.Empty);
    }

    public void UpdateUserData(UserItemDataDto data)
    {
        Item.UserData = data;
        OnPropertyChanged(nameof(IsPlayed));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressVisibility));
        OnPropertyChanged(nameof(ProgressDone));
        OnPropertyChanged(nameof(ProgressLeft));
        OnPropertyChanged(nameof(PlayedVisibility));
        OnPropertyChanged(nameof(UnplayedBadge));
        OnPropertyChanged(nameof(UnplayedVisibility));
        OnPropertyChanged(nameof(WatchedSeriesVisibility));
        OnPropertyChanged(nameof(RemainingText));
        OnPropertyChanged(nameof(UnplayedTooltip));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(PlayTooltip));
        OnPropertyChanged(nameof(PlayAccessibleName));
    }
}
