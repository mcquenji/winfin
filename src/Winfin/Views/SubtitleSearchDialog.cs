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
    private readonly ListView _results = new() { SelectionMode = ListViewSelectionMode.Single, Height = 380 };
    private readonly InfoBar _info = new() { IsOpen = false, IsClosable = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    public SubtitleAttachResult? Result { get; private set; }

    public SubtitleSearchDialog(BaseItemDto item, MediaSourceInfo? source, string? streamUrl)
    {
        _item = item;
        _source = source;
        _streamUrl = streamUrl;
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
        panel.Children.Add(_results);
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
        _progress.Visibility = Visibility.Visible;
        _search.IsEnabled = false;
        _status.Text = "Searching…";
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
            foreach (var c in all) _results.Items.Add(BuildRow(c));
            _status.Text = all.Count == 0 ? "No subtitles found." : $"{all.Count} results from {groups.Count(g => g.Results.Count > 0)} provider(s). Best matches first.";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _status.Text = "Search failed: " + e.Message; }
        finally
        {
            if (!cts.IsCancellationRequested) { _progress.Visibility = Visibility.Collapsed; _search.IsEnabled = true; }
        }
    }

    private static ListViewItem BuildRow(SubtitleCandidate c)
    {
        var sp = new StackPanel { Padding = new Thickness(0, 6, 0, 6), Spacing = 2 };
        sp.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(c.Name) ? "(unnamed)" : c.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock
        {
            Text = c.Info + (c.Comment != null ? " · " + c.Comment : ""),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        ToolTipService.SetToolTip(sp, c.Name);
        return new ListViewItem { Content = sp, Tag = c };
    }

    private async void OnDownload(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_results.SelectedItem is not ListViewItem { Tag: SubtitleCandidate c } || _ctx == null) return;
        var deferral = args.GetDeferral();
        args.Cancel = true;
        IsPrimaryButtonEnabled = false;
        _progress.Visibility = Visibility.Visible;
        _status.Text = $"Downloading from {c.ProviderName}…";
        try
        {
            Result = await App.Subtitles.DownloadAsync(c, _ctx, CancellationToken.None);
            if (Result.UploadError != null) App.Window.ShowMessage("Subtitle loaded", Result.UploadError, InfoBarSeverity.Warning);
            else App.Window.ShowMessage("Subtitle added", Result.UploadedToJellyfin ? "Downloaded and saved to Jellyfin." : "Downloaded.", InfoBarSeverity.Success);
            args.Cancel = false;
        }
        catch (Exception e)
        {
            _status.Text = "Download failed: " + e.Message;
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            _progress.Visibility = Visibility.Collapsed;
            deferral.Complete();
        }
    }
}

