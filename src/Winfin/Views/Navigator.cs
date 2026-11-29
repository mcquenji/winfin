using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed class PlayRequest
{
    public required BaseItemDto Item { get; init; }
    /// <summary>Start position; null resumes from the saved position.</summary>
    public long? StartTicks { get; init; }
    public string? MediaSourceId { get; init; }
}

public sealed class LibraryArgs
{
    public string? ParentId { get; init; }
    public string Title { get; init; } = "";
    public string? CollectionType { get; init; }
    public bool IsFavorites { get; init; }
    public string? PersonId { get; init; }
    public string? Genre { get; init; }

    public static LibraryArgs ForLibrary(BaseItemDto lib) => new() { ParentId = lib.Id, Title = lib.Name ?? "", CollectionType = lib.CollectionType };
    public static LibraryArgs Favorites() => new() { Title = "Favorites", IsFavorites = true };
}

public static class Navigator
{
    public static void OpenItem(BaseItemDto item)
    {
        switch (item.Type)
        {
            case "CollectionFolder" or "Folder" or "UserView":
                App.Window.Navigate(typeof(LibraryPage), new LibraryArgs { ParentId = item.Id, Title = item.Name ?? "", CollectionType = item.CollectionType });
                break;
            case "Person":
                App.Window.Navigate(typeof(LibraryPage), new LibraryArgs { PersonId = item.Id, Title = item.Name ?? "" });
                break;
            default:
                App.Window.Navigate(typeof(ItemPage), item.Id);
                break;
        }
    }

    public static void Play(BaseItemDto item, bool fromStart = false)
        => App.Window.OpenPlayer(new PlayRequest { Item = item, StartTicks = fromStart ? 0 : null });

    /// <summary>Plays a series/season: resumes the next-up episode or starts at the first one.</summary>
    public static async Task PlaySeriesAsync(BaseItemDto seriesOrSeason)
    {
        try
        {
            string seriesId = seriesOrSeason.IsSeries ? seriesOrSeason.Id : seriesOrSeason.SeriesId ?? seriesOrSeason.Id;
            BaseItemDto? target = null;
            if (seriesOrSeason.IsSeries)
                target = (await App.Client.GetNextUpAsync(1, seriesId)).Items.FirstOrDefault();
            if (target == null)
            {
                var eps = (await App.Client.GetEpisodesAsync(seriesId, seriesOrSeason.IsSeason ? seriesOrSeason.Id : null)).Items;
                target = eps.FirstOrDefault(e => e.UserData?.Played != true) ?? eps.FirstOrDefault();
            }
            if (target != null) Play(target);
        }
        catch (Exception e) { App.Window.ShowMessage("Couldn't start playback", e.Message, InfoBarSeverity.Error); }
    }

    /// <summary>Common click handler for lists of <see cref="ItemViewModel"/>.</summary>
    public static void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ItemViewModel vm) OpenItem(vm.Item);
    }

    /// <summary>Click handler that resumes playback directly (continue watching / next up).</summary>
    public static void OnPlayItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ItemViewModel vm) Play(vm.Item);
    }

    /// <summary>Attaches a right-click menu with play / details / played / favorite actions.</summary>
    public static void AttachContextMenu(ListViewBase list)
    {
        list.ContextRequested += (s, args) =>
        {
            if (args.OriginalSource is not FrameworkElement fe || fe.DataContext is not ItemViewModel vm) return;
            var menu = Popups.Acrylic(new MenuFlyout());
            if (vm.Item.IsPlayable)
            {
                Add(menu, "Play", "", () => Play(vm.Item));
                if (vm.Item.UserData?.PlaybackPositionTicks > 0) Add(menu, "Play from beginning", "", () => Play(vm.Item, fromStart: true));
            }
            else if (vm.Item.IsSeries || vm.Item.IsSeason) Add(menu, "Play", "", () => _ = PlaySeriesAsync(vm.Item));
            Add(menu, "Open details", "", () => OpenItem(vm.Item));
            if (vm.Item.IsEpisode && vm.Item.SeriesId != null) Add(menu, "Go to series", "", () => App.Window.Navigate(typeof(ItemPage), vm.Item.SeriesId));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add(menu, vm.IsPlayed ? "Mark unwatched" : "Mark watched", vm.IsPlayed ? "" : "", async () =>
            {
                try { vm.UpdateUserData(await App.Client.SetPlayedAsync(vm.Id, !vm.IsPlayed)); } catch (Exception ex) { App.Window.ShowMessage("Failed", ex.Message, InfoBarSeverity.Error); }
            });
            Add(menu, vm.IsFavorite ? "Remove from favorites" : "Add to favorites", vm.IsFavorite ? "" : "", async () =>
            {
                try { vm.UpdateUserData(await App.Client.SetFavoriteAsync(vm.Id, !vm.IsFavorite)); } catch (Exception ex) { App.Window.ShowMessage("Failed", ex.Message, InfoBarSeverity.Error); }
            });
            if (args.TryGetPosition(fe, out var point)) menu.ShowAt(fe, point); else menu.ShowAt(fe);
            args.Handled = true;
        };
    }

    private static void Add(MenuFlyout menu, string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }
}
