using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.ViewModels;

namespace Winfin.Views;

/// <summary>The last row of the search dropdown: everything that matches, on the search page.</summary>
public sealed record SearchAllSuggestion(string Query, bool HasTitles)
{
    public string Text => HasTitles ? $"See all results for “{Query}”" : $"No titles found. Search all for “{Query}”";
}

/// <summary>Title rows and the "See all results" row of the search dropdown.</summary>
public sealed partial class SearchSuggestionTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Title { get; set; }
    public DataTemplate? SearchAll { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is SearchAllSuggestion ? SearchAll : Title;
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>
/// The dropdown under the title bar's search field: the best matching titles while typing. A row opens the title, its
/// play button starts it right away, and Enter (or the last row) shows all results on the search page.
/// </summary>
public sealed class SearchSuggestions
{
    private const int MaxRows = 8;
    /// <summary>Episodes only fill what movies, shows and collections leave free, but always get a few rows.</summary>
    private const int MinEpisodeRows = 2;

    private readonly AutoSuggestBox _box;
    private readonly DispatcherQueueTimer _delay;
    private CancellationTokenSource? _cts;

    public SearchSuggestions(AutoSuggestBox box)
    {
        _box = box;
        // Wait for a short pause in typing, so the server isn't asked on every key.
        _delay = box.DispatcherQueue.CreateTimer();
        _delay.Interval = TimeSpan.FromMilliseconds(220);
        _delay.IsRepeating = false;
        _delay.Tick += (_, _) => _ = LoadAsync(_box.Text.Trim());
        box.TextChanged += (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            _cts?.Cancel();
            if (IsLongEnough(_box.Text.Trim())) _delay.Start();
            else Close();
        };
        box.QuerySubmitted += (_, args) =>
        {
            string query = args.QueryText.Trim();
            Close();
            if (args.ChosenSuggestion is ItemViewModel vm) Navigator.OpenItem(vm.Item);
            else if (query.Length > 0) App.Window.Navigate(typeof(SearchPage), query);
        };
    }

    /// <summary>One letter matches half the library; one Chinese or Japanese character is already a word.</summary>
    private static bool IsLongEnough(string query) => query.Length >= 2 || query.Length == 1 && query[0] >= 0x2E80;

    /// <summary>Closes the dropdown and drops any answer still on its way.</summary>
    public void Close()
    {
        _delay.Stop();
        _cts?.Cancel();
        _box.IsSuggestionListOpen = false;
        _box.ItemsSource = null;
    }

    private async Task LoadAsync(string query)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Task<ItemsResult> Search(string types, int limit)
            => App.Client.GetItemsAsync(new JellyfinClient.ItemQuery { SearchTerm = query, IncludeItemTypes = types, Limit = limit }, cts.Token);
        try
        {
            var titlesTask = Search("Movie,Series,BoxSet", 40);
            var episodesTask = Search("Episode", 20);
            await Task.WhenAll(titlesTask, episodesTask);
            if (cts.IsCancellationRequested) return;

            var titles = SearchPage.Rank(titlesTask.Result.Items, query);
            var episodes = SearchPage.Rank(episodesTask.Result.Items, query);
            int titleRows = Math.Min(titles.Count, MaxRows - Math.Min(episodes.Count, MinEpisodeRows));
            var rows = titles.Take(titleRows).Concat(episodes.Take(MaxRows - titleRows))
                .Select(i => (object)new ItemViewModel(i, episodeTitleFirst: true)).ToList();
            rows.Add(new SearchAllSuggestion(query, rows.Count > 0));
            _box.ItemsSource = rows;
            // Someone who has clicked elsewhere meanwhile doesn't want a list popping up.
            if (Shelf.FindChild<TextBox>(_box) is { FocusState: not FocusState.Unfocused }) _box.IsSuggestionListOpen = true;
            App.DevReady("suggestions");
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            // Enter still searches, and the search page explains what's wrong.
            Log.Warn("Search suggestions failed: " + e.Message);
            if (!cts.IsCancellationRequested) Close();
        }
    }
}
