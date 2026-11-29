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

    public ItemViewModel(BaseItemDto item, bool landscapeSeriesArt = false)
    {
        Item = item;
        _landscapeSeriesArt = landscapeSeriesArt;
    }

    public string Id => Item.Id;
    public string Title => Item.IsEpisode ? Item.SeriesName ?? Item.Name ?? "" : Item.Name ?? "";

    public string Subtitle
    {
        get
        {
            if (Item.IsEpisode)
            {
                var code = EpisodeCode(Item);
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
    public Visibility PlayedVisibility => IsPlayed && !(Item.IsSeries || Item.IsSeason) ? Visibility.Visible : Visibility.Collapsed;
    public string UnplayedBadge => (Item.IsSeries || Item.IsSeason) && Item.UserData?.UnplayedItemCount is int u && u > 0 ? (u > 99 ? "99+" : u.ToString()) : "";
    public Visibility UnplayedVisibility => UnplayedBadge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WatchedSeriesVisibility => (Item.IsSeries || Item.IsSeason) && IsPlayed ? Visibility.Visible : Visibility.Collapsed;

    public string Overview => Item.Overview ?? "";
    public string RunTimeText => Item.RunTime is TimeSpan t ? FormatRuntime(t) : "";

    public string RemainingText
    {
        get
        {
            if (Item.RunTimeTicks is not long total) return "";
            var pos = Item.UserData?.PlaybackPositionTicks ?? 0;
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
    }
}
