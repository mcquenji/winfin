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

    private readonly ComboBox _language = new() { Header = "Language", MinWidth = 220 };
    private readonly Button _search = new() { Content = "Search", VerticalAlignment = VerticalAlignment.Bottom };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };
    private readonly ListView _results = new() { SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(0, 4, 0, 4) };
    private readonly FontIcon _emptyIcon = new() { Glyph = "", FontSize = 40 };
    private readonly TextBlock _emptyTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _emptyBody = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Opacity = 0.75 };
    private readonly StackPanel _empty = new() { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly InfoBar _info = new() { IsOpen = false, IsClosable = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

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

        foreach (var l in Languages.All) _language.Items.Add(new ComboBoxItem { Content = l.Display, Tag = l.Code3 });
        var first = App.Settings.Current.SubtitleLanguages.FirstOrDefault() ?? "eng";
        _language.SelectedItem = _language.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Languages.Normalize(first)) ?? _language.Items[0];

        _search.Click += async (_, _) => await SearchAsync();
        _results.SelectionChanged += (_, _) => IsPrimaryButtonEnabled = _results.SelectedItem is ListViewItem;

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(_language);
        header.Children.Add(_search);

        var name = item.IsEpisode ? $"{item.SeriesName} {ViewModels.ItemViewModel.EpisodeCode(item)} – {item.Name}" : item.Name;
        var panel = new StackPanel { Spacing = 12, MinWidth = 760 };
        panel.Children.Add(new TextBlock { Text = name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(header);
        panel.Children.Add(_progress);
        panel.Children.Add(_info);
        panel.Children.Add(_status);

        // Results live in a card, with an empty state instead of a blank box when nothing was found.
        _emptyIcon.Opacity = 0.45;
        _emptyIcon.Margin = new Thickness(0, 0, 0, 6);
        _emptyTitle.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        _empty.Children.Add(_emptyIcon);
        _empty.Children.Add(_emptyTitle);
        _empty.Children.Add(_emptyBody);
        var area = new Grid();
        area.Children.Add(_results);
        area.Children.Add(_empty);
        panel.Children.Add(new Border
        {
            Height = 380,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            Child = area,
        });
        Content = panel;

        PrimaryButtonClick += OnDownload;
        Opened += async (_, _) => await SearchAsync();
        Closed += (_, _) => _cts?.Cancel();

        if (!App.Subtitles.Providers.Any(p => p.IsEnabled))
        {
            _info.Severity = InfoBarSeverity.Warning;
            _info.Message = "No subtitle providers are enabled. Enable Jellyfin, Jimaku, OpenSubtitles or SubDL in Settings → Subtitle downloads.";
            _info.IsOpen = true;
        }
    }

    private async Task SearchAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var lang = (_language.SelectedItem as ComboBoxItem)?.Tag as string ?? "eng";
        _results.Items.Clear();
        _empty.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _search.IsEnabled = false;
        SetStatus("Searching…");
        try
        {
            _ctx ??= await App.Subtitles.CreateContextAsync(_item, _source, _streamUrl, cts.Token);
            var groups = await App.Subtitles.SearchAllAsync(_ctx, lang, cts.Token);
            var errors = groups.Where(g => g.Error != null).Select(g => $"{g.Provider.Name}: {g.Error}").ToList();
            if (errors.Count > 0)
            {
                _info.Severity = InfoBarSeverity.Warning;
                _info.Title = "Some providers failed";
                _info.Message = string.Join("\n", errors);
                _info.IsOpen = true;
            }
            var all = groups.SelectMany(g => g.Results).OrderByDescending(c => c.Score).ToList();
            for (int i = 0; i < all.Count; i++) _results.Items.Add(BuildRow(all[i], best: i == 0 && all.Count > 1));
            if (all.Count > 0) _results.SelectedIndex = 0;
            SetStatus(all.Count == 0 ? "" : $"{all.Count} results from {groups.Count(g => g.Results.Count > 0)} provider(s). Best matches first.");
            if (all.Count == 0)
            {
                var language = (_language.SelectedItem as ComboBoxItem)?.Content as string ?? lang;
                ShowEmpty("", $"No {language} subtitles found",
                    groups.Count == 0 ? "No subtitle providers are enabled. Turn some on in Settings → Subtitle downloads."
                                      : "Try another language, or enable more providers in Settings → Subtitle downloads.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            SetStatus("");
            ShowEmpty("", "Search failed", e.Message);
        }
        finally
        {
            if (!cts.IsCancellationRequested) { _progress.Visibility = Visibility.Collapsed; _search.IsEnabled = true; }
        }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowEmpty(string glyph, string title, string body)
    {
        _emptyIcon.Glyph = glyph;
        _emptyTitle.Text = title;
        _emptyBody.Text = body;
        _empty.Visibility = Visibility.Visible;
    }

    private static ListViewItem BuildRow(SubtitleCandidate c, bool best)
    {
        var sp = new StackPanel { Padding = new Thickness(4, 8, 4, 8), Spacing = 3 };

        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(c.Name) ? "(unnamed)" : c.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 560,
        });
        if (best) title.Children.Add(Badge("Best match"));
        if (c.HashMatch) title.Children.Add(Badge("Exact file match"));
        sp.Children.Add(title);

        // Secondary lines use opacity rather than a looked-up brush, so they stay readable in both themes.
        sp.Children.Add(new TextBlock { Text = c.Info, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });
        if (CleanComment(c.Comment) is string comment)
            sp.Children.Add(new TextBlock { Text = comment, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });

        ToolTipService.SetToolTip(sp, c.Name);
        return new ListViewItem { Content = sp, Tag = c, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }

    private static Border Badge(string text) => new()
    {
        Padding = new Thickness(6, 1, 6, 2),
        CornerRadius = new CornerRadius(4),
        VerticalAlignment = VerticalAlignment.Center,
        Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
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
        if (_results.SelectedItem is not ListViewItem { Tag: SubtitleCandidate c } || _ctx == null) return;
        var deferral = args.GetDeferral();
        args.Cancel = true;
        IsPrimaryButtonEnabled = false;
        _progress.Visibility = Visibility.Visible;
        SetStatus($"Downloading from {c.ProviderName}…");
        try
        {
            Result = await App.Subtitles.DownloadAsync(c, _ctx, CancellationToken.None);
            if (Result.UploadError != null) App.Window.ShowMessage("Subtitle loaded", Result.UploadError, InfoBarSeverity.Warning);
            else App.Window.ShowMessage("Subtitle added", Result.UploadedToJellyfin ? "Downloaded and saved to Jellyfin." : "Downloaded.", InfoBarSeverity.Success);
            args.Cancel = false;
        }
        catch (Exception e)
        {
            SetStatus("Download failed: " + e.Message);
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            _progress.Visibility = Visibility.Collapsed;
            deferral.Complete();
        }
    }
}

