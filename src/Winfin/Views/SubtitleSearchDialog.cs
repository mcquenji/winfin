using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.Subtitles;

namespace Winfin.Views;

/// <summary>Search all enabled providers, pick a result, download it and attach it to Jellyfin.</summary>
public sealed partial class SubtitleSearchDialog : ContentDialog
{
    private readonly BaseItemDto _item;
    private readonly MediaSourceInfo? _source;
    private readonly string? _streamUrl;
    private SubtitleSearchContext? _ctx;
    private CancellationTokenSource? _cts;
    private bool _initializing = true;

    private readonly ComboBox _language = new() { Header = "Language", MinWidth = 220 };
    private readonly Button _search = new() { Content = "Search again", VerticalAlignment = VerticalAlignment.Bottom };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };
    private readonly ListView _results = new() { SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(0, 4, 0, 4) };
    private readonly FontIcon _emptyIcon = new() { Glyph = "", FontSize = 32 };
    private readonly TextBlock _emptyTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _emptyBody = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 };
    private readonly StackPanel _emptyActions = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _empty = new() { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(16, 24, 16, 24) };
    private readonly InfoBar _info = new() { IsOpen = false, IsClosable = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Border _resultsCard;

    public SubtitleAttachResult? Result { get; private set; }

    public SubtitleSearchDialog(BaseItemDto item, MediaSourceInfo? source, string? streamUrl)
    {
        _item = item;
        _source = source;
        _streamUrl = streamUrl;
        // Dialogs live in the popup layer, outside the themed window root: follow the app theme explicitly.
        RequestedTheme = App.Window.CurrentTheme;
        Title = "Download subtitles";
        PrimaryButtonText = "Download";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        IsPrimaryButtonEnabled = false;
        Resources["ContentDialogMaxWidth"] = 900.0;

        foreach (var l in Languages.All) _language.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Code3 });
        var first = App.Settings.Current.SubtitleLanguages.FirstOrDefault() ?? "eng";
        _language.SelectedItem = _language.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Languages.Normalize(first)) ?? _language.Items[0];
        // Picking another language searches right away; results from the previous language never stay downloadable.
        _language.SelectionChanged += async (_, _) => { if (!_initializing) await SearchAsync(); };

        _search.Click += async (_, _) => await SearchAsync();
        _results.SelectionChanged += (_, _) => IsPrimaryButtonEnabled = _results.SelectedItem is ListViewItem;
        _results.SetValue(Microsoft.UI.Xaml.Automation.AutomationProperties.NameProperty, "Subtitle results");

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(_language);

        var name = item.IsEpisode ? $"{item.SeriesName} {ViewModels.ItemViewModel.EpisodeCode(item)} · {item.Name}" : item.Name;
        // Fits the window: never wider than the viewport allows, never taller than it can scroll.
        double windowWidth = App.Window.AppWindow.ClientSize.Width / (App.Window.Content?.XamlRoot?.RasterizationScale ?? 1);
        double windowHeight = App.Window.AppWindow.ClientSize.Height / (App.Window.Content?.XamlRoot?.RasterizationScale ?? 1);
        var panel = new StackPanel { Spacing = 12, Width = Math.Clamp(windowWidth - 120, 320, 760) };
        panel.Children.Add(new TextBlock
        {
            Text = name,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Margin = new Thickness(0, -8, 0, 0),
        });
        panel.Children.Add(header);
        panel.Children.Add(_progress);
        panel.Children.Add(_info);
        panel.Children.Add(_status);

        // Results live in a card, with an empty state instead of a blank box when nothing was found.
        _emptyIcon.Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        _emptyIcon.Margin = new Thickness(0, 0, 0, 4);
        _emptyTitle.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        _emptyBody.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        _empty.Children.Add(_emptyIcon);
        _empty.Children.Add(_emptyTitle);
        _empty.Children.Add(_emptyBody);
        _empty.Children.Add(_emptyActions);
        var area = new Grid();
        area.Children.Add(_results);
        area.Children.Add(_empty);
        _resultsCard = new Border
        {
            MinHeight = 120,
            MaxHeight = Math.Clamp(windowHeight - 380, 180, 420),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            Child = area,
        };
        panel.Children.Add(_resultsCard);
        Content = panel;

        PrimaryButtonClick += OnDownload;
        Opened += async (_, _) => { _initializing = false; await SearchAsync(); };
        Closed += (_, _) => _cts?.Cancel();
    }

    private string LanguageName(string code3) => Languages.DisplayName(code3);

    /// <summary>Opened from the player (it passes the stream), rather than from a detail page.</summary>
    private bool InPlayer => _streamUrl != null;

    private async Task SearchAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var lang = (_language.SelectedItem as ComboBoxItem)?.Tag as string ?? "eng";
        var langName = LanguageName(lang);
        _results.Items.Clear();
        IsPrimaryButtonEnabled = false;
        SetDownloadAvailable(true);
        _empty.Visibility = Visibility.Collapsed;
        _info.IsOpen = false;
        _progress.Visibility = Visibility.Visible;
        _search.IsEnabled = false;
        SetStatus($"Searching for {langName} subtitles…");

        if (!App.Subtitles.Providers.Any(p => p.IsEnabled))
        {
            _progress.Visibility = Visibility.Collapsed;
            _search.IsEnabled = true;
            SetStatus("");
            ShowEmpty("", "No subtitle providers are turned on",
                InPlayer ? "Turn on the Jellyfin server, Jimaku, OpenSubtitles or SubDL in Settings → Subtitle downloads (after this episode)."
                         : "Turn on the Jellyfin server, Jimaku, OpenSubtitles or SubDL in Settings to search for subtitles.", settings: true);
            return;
        }

        try
        {
            _ctx ??= await App.Subtitles.CreateContextAsync(_item, _source, _streamUrl, cts.Token);
            var groups = await App.Subtitles.SearchAllAsync(_ctx, lang, cts.Token);
            if (cts.IsCancellationRequested) return;
            var failed = groups.Where(g => g.Error != null).ToList();
            var all = groups.SelectMany(g => g.Results).OrderByDescending(c => c.Score).ToList();

            if (all.Count == 0 && failed.Count > 0 && failed.Count == groups.Count)
            {
                // Every provider failed: that's not "nothing found".
                SetStatus("");
                ShowEmpty("", "Couldn't reach the subtitle providers",
                    string.Join("\n", failed.Select(g => $"{g.Provider.Name}: {g.Error}")), retry: true);
                return;
            }
            if (failed.Count > 0)
            {
                _info.Severity = InfoBarSeverity.Warning;
                _info.Title = failed.Count == 1 ? $"{failed[0].Provider.Name} didn't respond" : "Some providers didn't respond";
                _info.Message = string.Join("\n", failed.Select(g => $"{g.Provider.Name}: {g.Error}"));
                _info.IsOpen = true;
            }

            for (int i = 0; i < all.Count; i++) _results.Items.Add(BuildRow(all[i], best: i == 0 && all.Count > 1));
            // Only a verified match (same file hash) is preselected; anything else needs an explicit pick.
            if (all.Count > 0 && all[0].HashMatch) _results.SelectedIndex = 0;
            int providers = groups.Count(g => g.Results.Count > 0);
            SetStatus(all.Count == 0 ? "" : $"{all.Count} {langName} result{(all.Count == 1 ? "" : "s")} from {providers} provider{(providers == 1 ? "" : "s")}, best matches first. Pick one to download.");
            if (all.Count > 0) Announce(_status.Text);
            if (all.Count == 0)
                ShowEmpty("", $"No {langName} subtitles found",
                    InPlayer ? "Try another language. More providers can be turned on in Settings → Subtitle downloads."
                             : "Try another language, or turn on more providers in Settings.", settings: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (cts.IsCancellationRequested) return;
            SetStatus("");
            ShowEmpty("", "Search failed", e.Message, retry: true);
        }
        finally
        {
            if (!cts.IsCancellationRequested) { _progress.Visibility = Visibility.Collapsed; _search.IsEnabled = true; App.DevReady("subs"); }
        }
    }

    /// <summary>Download only appears when there are results to pick from; otherwise Close is the only action.</summary>
    private void SetDownloadAvailable(bool available)
    {
        PrimaryButtonText = available ? "Download" : "";
        CloseButtonText = available ? "Cancel" : "Close";
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowEmpty(string glyph, string title, string body, bool retry = false, bool chooseLanguage = false, bool settings = false)
    {
        SetDownloadAvailable(false);
        Announce($"{title}. {body}");
        _emptyIcon.Glyph = glyph;
        _emptyTitle.Text = title;
        _emptyBody.Text = body;
        _emptyActions.Children.Clear();
        if (retry)
        {
            var b = new Button { Content = "Try again", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            b.Click += async (_, _) => await SearchAsync();
            _emptyActions.Children.Add(b);
        }
        if (chooseLanguage)
        {
            var b = new Button { Content = "Choose another language" };
            b.Click += (_, _) => { _language.Focus(FocusState.Keyboard); _language.IsDropDownOpen = true; };
            _emptyActions.Children.Add(b);
        }
        // From the player this would end playback, so there it's only mentioned in the text.
        if (settings && !InPlayer)
        {
            var b = new Button { Content = "Subtitle download settings" };
            b.Click += (_, _) => { Hide(); App.Window.OpenSettings("Downloads"); };
            _emptyActions.Children.Add(b);
        }
        _empty.Visibility = Visibility.Visible;
    }

    private static ListViewItem BuildRow(SubtitleCandidate c, bool best)
    {
        var sp = new StackPanel { Padding = new Thickness(4, 8, 4, 8), Spacing = 3 };
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        // Line 1: the release name, which is how versions differ (wraps to two lines before trimming). Only a
        // verified file-hash match earns a badge; ranking alone isn't evidence.
        if (c.HashMatch) sp.Children.Add(Badge("Exact file match", accent: true));
        sp.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(c.Name) ? "(unnamed)" : c.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        // Line 2: where it comes from and what kind of file it is (wraps on narrow dialogs).
        var details = new List<string> { c.ProviderName, c.LanguageName };
        if (c.HearingImpaired) details.Add("SDH");
        if (c.Forced) details.Add("Forced");
        if (c.MachineTranslated) details.Add("Machine translated");
        if (c.Format != null) details.Add(c.Format.ToUpperInvariant());
        if (c.Downloads is int d) details.Add($"{d:N0} downloads");
        if (c.Rating is double r && r > 0) details.Add($"★ {r:0.0}");
        if (c.Author != null) details.Add("by " + c.Author);
        if (CleanComment(c.Comment) is string comment) details.Add(comment);
        sp.Children.Add(new TextBlock { Text = string.Join(" · ", details), Foreground = secondary, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });

        ToolTipService.SetToolTip(sp, c.Name);
        var row = new ListViewItem { Content = sp, Tag = c, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var flags = new List<string>();
        if (c.HashMatch) flags.Add("exact file match");
        if (c.HearingImpaired) flags.Add("SDH");
        if (c.Forced) flags.Add("forced");
        if (c.MachineTranslated) flags.Add("machine translated");
        if (c.Format != null) flags.Add(c.Format.ToUpperInvariant());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{c.LanguageName} from {c.ProviderName}{(flags.Count > 0 ? ", " + string.Join(", ", flags) : "")}: {c.Name}");
        return row;
    }

    private void Announce(string text)
    {
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(_status)
                   ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(_status);
        peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, text, "subtitle-search");
    }

    private static Border Badge(string text, bool accent = false) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(6, 1, 6, 2),
        CornerRadius = new CornerRadius(4),
        VerticalAlignment = VerticalAlignment.Center,
        Background = (Brush)Application.Current.Resources[accent ? "WinfinAccentFillBrush" : "ControlFillColorSecondaryBrush"],
        BorderBrush = accent ? null : (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
        BorderThickness = new Thickness(accent ? 0 : 1),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources[accent ? "WinfinOnAccentBrush" : "TextFillColorPrimaryBrush"],
        },
    };

    /// <summary>First meaningful line of an uploader comment (they often contain banners like "=====").</summary>
    private static string? CleanComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return null;
        var line = comment.Split('\n', '\r')
            .Select(l => l.Trim().Trim('-', '=', '*', '#', '~', '_', ' '))
            .FirstOrDefault(l => l.Length > 2);
        return line;
    }

    private async void OnDownload(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_results.SelectedItem is not ListViewItem { Tag: SubtitleCandidate c } || _ctx == null) { args.Cancel = true; return; }
        var deferral = args.GetDeferral();
        args.Cancel = true;
        IsPrimaryButtonEnabled = false;
        _language.IsEnabled = _search.IsEnabled = _results.IsEnabled = false;
        _progress.Visibility = Visibility.Visible;
        SetStatus($"Downloading from {c.ProviderName}…");
        try
        {
            Result = await App.Subtitles.DownloadAsync(c, _ctx, CancellationToken.None);
            if (!Result.UploadedToJellyfin && !InPlayer) App.Subtitles.RememberLocal(_item.Id, Result);
            string where = Result.UploadedToJellyfin ? "Saved to Jellyfin, so every app can use it."
                : InPlayer ? "Loaded for this playback (not saved to Jellyfin)."
                : "It loads automatically when you play this in Winfin (not saved to Jellyfin).";
            if (Result.UploadError != null) App.Window.ShowMessage("Subtitle downloaded", $"{where} Couldn't save it to Jellyfin: {Result.UploadError}", InfoBarSeverity.Warning);
            else App.Window.ShowMessage("Subtitle added", where, InfoBarSeverity.Success);
            args.Cancel = false;
        }
        catch (Exception e)
        {
            SetStatus("Download failed: " + e.Message);
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            _language.IsEnabled = _search.IsEnabled = _results.IsEnabled = true;
            _progress.Visibility = Visibility.Collapsed;
            deferral.Complete();
        }
    }
}
