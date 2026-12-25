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
    /// <summary>The collection being played: when this title ends, the next one in it follows.</summary>
    public string? CollectionId { get; init; }
}

/// <summary>The title an item page shows, and the collection it was opened from (if any), which playback then continues through.</summary>
public sealed record ItemArgs(string Id, string? CollectionId = null);

public sealed class LibraryArgs
{
    public string? ParentId { get; init; }
    public string Title { get; init; } = "";
    public string? CollectionType { get; init; }
    public bool IsFavorites { get; init; }
    public string? PersonId { get; init; }
    public string? Genre { get; init; }

    /// <summary>Opens sorted by date added, newest first (for "See all" on a recently-added shelf).</summary>
    public bool NewestFirst { get; init; }

    public static LibraryArgs ForLibrary(BaseItemDto lib, bool newestFirst = false) => new() { ParentId = lib.Id, Title = lib.Name ?? "", CollectionType = lib.CollectionType, NewestFirst = newestFirst };
    public static LibraryArgs Favorites() => new() { Title = "Favorites", IsFavorites = true };
}

public static class Navigator
{
    public static void OpenItem(BaseItemDto item, string? collectionId = null)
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
                App.Window.Navigate(typeof(ItemPage), new ItemArgs(item.Id, collectionId));
                break;
        }
    }

    public static void Play(BaseItemDto item, bool fromStart = false, string? collectionId = null)
        => App.Window.OpenPlayer(new PlayRequest { Item = item, StartTicks = fromStart ? 0 : null, CollectionId = collectionId });

    /// <summary>Plays anything: a movie or episode itself, a show, season or collection from where you left off.</summary>
    public static async Task PlayAnyAsync(BaseItemDto item, string? collectionId = null)
    {
        try
        {
            if (await PlayableForAsync(item) is { } target) Play(target, collectionId: item.IsCollection ? item.Id : collectionId);
            else App.Window.ShowMessage("Nothing to play", $"“{item.Name}” has no videos yet.");
        }
        catch (Exception e) { App.Window.ShowMessage("Couldn't start playback", e.Message, InfoBarSeverity.Error); }
    }

    /// <summary>
    /// The video to play for an item: itself, or for a show or season the episode to continue with (in progress, next
    /// up, first unwatched, else the first one). A collection continues the same way with one of its titles.
    /// </summary>
    public static async Task<BaseItemDto?> PlayableForAsync(BaseItemDto item, CancellationToken ct = default)
    {
        if (item.IsPlayable) return item;
        if (item.IsCollection) return await PlayableInCollectionAsync(await App.Client.GetCollectionItemsAsync(item.Id, ct), ct);
        if (item.IsSeries && await NextEpisodeAsync(item.Id, ct) is { } next) return next;
        string? seriesId = item.IsSeries ? item.Id : item.IsSeason ? item.SeriesId : null;
        if (seriesId == null) return null;
        var eps = (await App.Client.GetEpisodesAsync(seriesId, item.IsSeason ? item.Id : null, ct)).Items;
        return eps.FirstOrDefault(e => e.UserData?.Played != true) ?? eps.FirstOrDefault();
    }

    /// <summary>Where to continue a collection: a title in progress, else the first unwatched one, else the first.</summary>
    public static async Task<BaseItemDto?> PlayableInCollectionAsync(IEnumerable<BaseItemDto> titles, CancellationToken ct = default)
    {
        foreach (var title in titles.Where(t => !t.IsCollection)
                     .OrderBy(t => t.IsPlayable && ItemViewModel.ResumeTicks(t) > 0 ? 0 : t.UserData?.Played != true ? 1 : 2))
            if (await PlayableForAsync(title, ct) is { } target) return target;
        return null;
    }

    /// <summary>The episode to continue a series with: an episode in progress first, otherwise the next unwatched one.</summary>
    public static async Task<BaseItemDto?> NextEpisodeAsync(string seriesId, CancellationToken ct = default)
    {
        var resumeTask = App.Client.GetResumeAsync(1, seriesId, ct);
        var nextUpTask = App.Client.GetNextUpAsync(1, seriesId, ct);
        try { await Task.WhenAll(resumeTask, nextUpTask); } catch when (nextUpTask.IsCompletedSuccessfully) { }
        var resume = resumeTask.IsCompletedSuccessfully ? resumeTask.Result.Items.FirstOrDefault() : null;
        return resume ?? nextUpTask.Result.Items.FirstOrDefault();
    }

    /// <summary>Common click handler for lists of <see cref="ItemViewModel"/>.</summary>
    public static void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ItemViewModel vm) OpenItem(vm.Item, vm.CollectionId);
    }

    /// <summary>Click handler that resumes playback directly (continue watching / next up).</summary>
    public static void OnPlayItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ItemViewModel vm) Play(vm.Item, collectionId: vm.CollectionId);
    }

    /// <summary>Attaches a right-click (and Shift+F10 / menu key) menu with play / details / played / favorite actions.</summary>
    public static void AttachContextMenu(ListViewBase list)
    {
        list.ContextRequested += (s, args) =>
        {
            if (args.OriginalSource is not FrameworkElement fe || fe.DataContext is not ItemViewModel vm) return;
            var menu = BuildMenu(vm);
            if (args.TryGetPosition(fe, out var point)) menu.ShowAt(fe, point); else menu.ShowAt(fe);
            args.Handled = true;
        };
    }

    public static MenuFlyout BuildMenu(ItemViewModel vm)
    {
        var menu = Popups.Themed(new MenuFlyout());
        if (vm.Item.IsPlayable)
        {
            bool resumable = vm.Item.UserData?.PlaybackPositionTicks > 0;
            Add(menu, resumable ? "Resume" : "Play", "", () => Play(vm.Item, collectionId: vm.CollectionId));
            if (resumable) Add(menu, "Play from beginning", "", () => Play(vm.Item, fromStart: true, collectionId: vm.CollectionId));
        }
        else if (vm.Item.IsSeries || vm.Item.IsSeason || vm.Item.IsCollection) Add(menu, "Play", "", () => _ = PlayAnyAsync(vm.Item, vm.CollectionId));
        Add(menu, vm.Item.IsEpisode ? "Episode details" : "Details", "", () => OpenItem(vm.Item, vm.CollectionId));
        if (vm.Item.IsEpisode && vm.Item.SeriesId != null) Add(menu, "Go to series", "", () => App.Window.Navigate(typeof(ItemPage), new ItemArgs(vm.Item.SeriesId)));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(menu, vm.IsPlayed ? "Mark as unwatched" : "Mark as watched", vm.IsPlayed ? "" : "", async () =>
        {
            try { vm.UpdateUserData(await App.Client.SetPlayedAsync(vm.Id, !vm.IsPlayed)); } catch (Exception ex) { App.Window.ShowMessage("Couldn't update watched state", ex.Message, InfoBarSeverity.Error); }
        });
        Add(menu, vm.IsFavorite ? "Remove from favorites" : "Add to favorites", vm.IsFavorite ? "" : "", async () =>
        {
            try { vm.UpdateUserData(await App.Client.SetFavoriteAsync(vm.Id, !vm.IsFavorite)); } catch (Exception ex) { App.Window.ShowMessage("Couldn't update favorites", ex.Message, InfoBarSeverity.Error); }
        });
        return menu;
    }

    private static void Add(MenuFlyout menu, string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }
}
