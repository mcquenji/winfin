using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI;
using Winfin.Core;

namespace Winfin.Views;

/// <summary>Row of a reorderable preference list (languages, providers).</summary>
public sealed partial class OrderedRow(string key, string label, ObservableCollection<OrderedRow> owner, bool removable = true) : INotifyPropertyChanged
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Position => $"{owner.IndexOf(this) + 1}.";
    public Visibility RemoveVisibility => removable ? Visibility.Visible : Visibility.Collapsed;
    public bool CanMoveUp => owner.IndexOf(this) > 0;
    public bool CanMoveDown => owner.IndexOf(this) < owner.Count - 1;
    /// <summary>The last remaining language can't be removed: track selection needs at least one.</summary>
    public bool CanRemove => owner.Count > 1;
    public string UpName => $"Move {Label} up";
    public string DownName => $"Move {Label} down";
    public string RemoveName => $"Remove {Label}";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void RefreshPosition()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Position)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanMoveUp)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanMoveDown)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRemove)));
    }

    public void Up() { int i = owner.IndexOf(this); if (i > 0) owner.Move(i, i - 1); }
    public void Down() { int i = owner.IndexOf(this); if (i >= 0 && i < owner.Count - 1) owner.Move(i, i + 1); }
    public void Remove() => owner.Remove(this);
}

public sealed partial class SettingsPage : Page
{
    private static AppSettings S => App.Settings.Current;
    // True until Load() has applied the saved values: controls coerce their initial values (e.g. a slider snapping
    // to its Minimum) while the page is being created, and those must never be written back as user changes.
    private bool _loading = true;
    private readonly ObservableCollection<OrderedRow> _audio = [];
    private readonly ObservableCollection<OrderedRow> _subs = [];
    private readonly ObservableCollection<OrderedRow> _providers = [];

    private static readonly Dictionary<string, string> ProviderNames = new()
    {
        ["jellyfin"] = "Jellyfin server", ["jimaku"] = "Jimaku", ["opensubtitles"] = "OpenSubtitles.com", ["subdl"] = "SubDL",
    };

    public SettingsPage()
    {
        InitializeComponent();
        SettingsScroller.SizeChanged += (_, e) => { SettingsHost.Width = e.NewSize.Width; UpdateSectionNav(Math.Min(1000, e.NewSize.Width - 72)); };
        AudioLangList.ItemsSource = _audio;
        SubLangList.ItemsSource = _subs;
        ProviderOrderList.ItemsSource = _providers;
        _audio.CollectionChanged += (_, _) => { OrderChanged(_audio, l => S.AudioLanguages = l); UpdateLanguageSummaries(); };
        _subs.CollectionChanged += (_, _) => { OrderChanged(_subs, l => S.SubtitleLanguages = l); UpdateLanguageSummaries(); };
        _providers.CollectionChanged += (_, _) => OrderChanged(_providers, l => S.ProviderOrder = l);
        Popups.KeepSuggestionsInWindow(AudioLangAdd);
        Popups.KeepSuggestionsInWindow(SubLangAdd);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Load();
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_DROPDOWN") == "1")
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SubModeBox.IsDropDownOpen = true);
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_FLYOUT") == "1")
            ClearMemoryButton.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                Popups.Themed(new Flyout { Content = new TextBlock { Text = "Flyout test", Margin = new Thickness(40) } }).ShowAt(ClearMemoryButton));
        if (e.Parameter is string section)
            SettingsScroller.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => JumpTo(section, moveFocus: false));
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { SettingsScroller_ViewChanged(null, null!); App.DevReady("settings"); });
        if (double.TryParse(Environment.GetEnvironmentVariable("WINFIN_DEV_SCROLL"), out var offset))
            SettingsScroller.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => SettingsScroller.ChangeView(null, offset, null, true));
    }

    private void Load()
    {
        _loading = true;
        Fill(_audio, S.AudioLanguages.Select(c => (c, Languages.DisplayName(c))), true);
        Fill(_subs, S.SubtitleLanguages.Select(c => (c, Languages.DisplayName(c))), true);
        var order = S.ProviderOrder.Concat(ProviderNames.Keys).Distinct().Where(ProviderNames.ContainsKey);
        Fill(_providers, order.Select(p => (p, ProviderNames[p])), false);

        Select(SubModeBox, S.SubtitleMode.ToString());
        PreferFullToggle.IsOn = S.PreferFullSubtitles;
        PreferStyledToggle.IsOn = S.PreferStyledSubtitles;
        AvoidSdhToggle.IsOn = S.AvoidHearingImpaired;
        RememberToggle.IsOn = S.RememberSeriesTracks;

        Select(AssOverrideBox, S.AssOverride.ToString());
        if (FontBox.Items.Count == 0)
            foreach (var f in new[] { "Segoe UI Semibold", "Segoe UI", "Arial", "Verdana", "Trebuchet MS", "Tahoma", "Calibri", "Noto Sans", "Roboto Medium", "Open Sans Semibold" })
                FontBox.Items.Add(f);
        FontBox.SelectedItem = FontBox.Items.Contains(S.SubtitleFont) ? S.SubtitleFont : null;
        FontBox.Text = S.SubtitleFont;
        FontSizeBox.Value = S.SubtitleFontSize;
        ScaleSlider.Value = S.SubtitleScale;
        BorderSlider.Value = S.SubtitleBorderSize;
        ShadowSlider.Value = S.SubtitleShadowOffset;
        BoxToggle.IsOn = S.SubtitleBackgroundBox;
        PosSlider.Value = 100 - S.SubtitlePosition;
        BlendToggle.IsOn = S.SubtitleBlendWithVideo;
        TextColorButton.Background = new SolidColorBrush(ParseColor(S.SubtitleColor));
        BorderColorButton.Background = new SolidColorBrush(ParseColor(S.SubtitleBorderColor));

        AutoDownloadToggle.IsOn = S.AutoDownloadSubtitles;
        UploadToggle.IsOn = S.UploadDownloadedSubtitles;
        JellyfinProvToggle.IsOn = S.JellyfinProviderEnabled;
        JimakuToggle.IsOn = S.JimakuEnabled;
        JimakuAnimeToggle.IsOn = S.JimakuAnimeOnly;
        OsToggle.IsOn = S.OpenSubtitlesEnabled;
        SubDlToggle.IsOn = S.SubDlEnabled;
        JimakuKeyBox.Password = Secrets.Get(Secrets.JimakuKey) ?? "";
        OsKeyBox.Password = Secrets.Get(Secrets.OpenSubtitlesKey) ?? "";
        OsPassBox.Password = Secrets.Get(Secrets.OpenSubtitlesPassword) ?? "";
        OsUserBox.Text = S.OpenSubtitlesUsername ?? "";
        SubDlKeyBox.Password = Secrets.Get(Secrets.SubDlKey) ?? "";

        Select(HwdecBox, S.HardwareDecoding);
        Select(QualityBox, S.Quality.ToString());
        DebandToggle.IsOn = S.Deband;
        SmoothToggle.IsOn = S.SmoothMotion;
        CacheBox.Value = S.CacheMegabytes;
        SeekStepBox.Value = S.SeekStepSeconds;
        FullscreenToggle.IsOn = S.StartFullscreen;
        AutoNextToggle.IsOn = S.AutoPlayNextEpisode;
        CountdownBox.Value = S.NextEpisodeCountdownSeconds;
        SkipButtonsToggle.IsOn = S.ShowSkipButtons;
        Select(SkipIntroBox, S.SkipIntro.ToString());
        Select(SkipRecapBox, S.SkipRecap.ToString());
        Select(SkipCreditsBox, S.SkipCredits.ToString());
        Select(SkipPreviewBox, S.SkipPreview.ToString());
        Select(SkipAdsBox, S.SkipAds.ToString());
        SkipDelayBox.Value = S.SkipDelaySeconds;
        ChapterDetectToggle.IsOn = S.DetectSegmentsFromChapters;
        ExtraOptionsBox.Text = S.ExtraMpvOptions;

        Select(ThemeBox, S.Theme.ToString());
        UpdatesToggle.IsOn = S.CheckForUpdates;
        UpdateCard.Description = $"Version {App.Version}" + (App.Updates.IsInstalled ? "" : " (development build, updates disabled)");
        UpdatesToggle.IsEnabled = CheckUpdatesButton.IsEnabled = App.Updates.IsInstalled;
        AccountCard.Description = $"{S.UserName} on {S.ServerName} ({S.ServerUrl})";
        AboutCard.Description = $"Version {App.Version}";
        UpdateClearMemoryButton();
        UpdateLanguageSummaries();
        _loading = false;
    }

    /// <summary>The collapsed language cards show the current order, so it can be read without expanding them.</summary>
    private void UpdateLanguageSummaries()
    {
        static string Summary(IEnumerable<OrderedRow> rows) => string.Join(", ", rows.Select(r => r.Label));
        AudioLangExpander.Description = _audio.Count > 0 ? $"{Summary(_audio)}. The first one the file has is picked." : "No preference: the file's default audio track is used.";
        SubLangExpander.Description = _subs.Count > 0 ? $"{Summary(_subs)}. Also used for automatic subtitle downloads." : "No preference.";
        UpdateSubModeDescription();
    }

    private FrameworkElement? SectionHeader(string? tag) => tag switch
    {
        "Languages" => LanguagesHeader,
        "Subtitles" => SubtitlesHeader,
        "Downloads" => DownloadsHeader,
        "Playback" => PlaybackHeader,
        "App" => AppHeader,
        _ => null,
    };

    public void JumpTo(string section, bool moveFocus)
    {
        if (SectionHeader(section) is not FrameworkElement target) return;
        var y = target.TransformToVisual(SettingsHost).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        SettingsScroller.ChangeView(null, Math.Max(0, y - 4), null);
        if (!moveFocus) return;
        // Keyboard users land on the section's first setting, not back on the shortcut.
        int i = SettingsContent.Children.IndexOf(target);
        var first = SettingsContent.Children.Skip(i + 1).OfType<Control>().FirstOrDefault();
        first?.Focus(FocusState.Keyboard);
    }

    private bool _syncingPicker;

    private void SectionPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingPicker && SectionPicker.SelectedItem is ComboBoxItem { Tag: string tag }) JumpTo(tag, moveFocus: false);
    }

    /// <summary>Section links when they fit on one line, a compact picker when they don't.</summary>
    private void UpdateSectionNav(double width)
    {
        JumpLinks.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        bool fits = JumpLinks.DesiredSize.Width <= width + 10;
        JumpLinksHost.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
        SectionPicker.Visibility = fits ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Describes the selected subtitle mode with the user's own languages, so the outcome is predictable.</summary>
    private void UpdateSubModeDescription()
    {
        // SelectionChanged can fire while the page is still being built.
        if (SubModeCard == null || SubModeBox == null) return;
        var langs = _subs.Select(r => r.Label).ToList();
        string list = langs.Count switch { 0 => "", 1 => langs[0], _ => string.Join(", ", langs.Take(langs.Count - 1)) + " or " + langs[^1] };
        SubModeCard.Description = TagOf(SubModeBox) switch
        {
            "Smart" when langs.Count > 0 => $"Audio in {list}: only signs and forced lines. Any other audio (say, Japanese): full subtitles.",
            "Smart" => "Add subtitle languages above to decide when full subtitles turn on.",
            "Always" => "Full subtitles whenever there's a track in one of your subtitle languages.",
            "OnlyForced" => "Only signs, songs and forced lines (translations of on-screen text).",
            "FileDefault" => "Whatever the file marks as its default subtitle track.",
            "Off" => "No subtitles unless you turn them on in the player.",
            _ => "",
        };
    }

    private void Jump_Click(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag as string;
        if (tag != null) JumpTo(tag, moveFocus: true);
    }

    /// <summary>Highlights the shortcut of the section currently at the top of the page.</summary>
    private void SettingsScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        string current = "Languages";
        foreach (var b in JumpLinks.Children.OfType<Button>())
        {
            if (SectionHeader(b.Tag as string) is not FrameworkElement h) continue;
            var y = h.TransformToVisual(SettingsScroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            if (y <= 48) current = (string)b.Tag;
        }
        // At the very bottom, the last section is the one being read even if its header never reaches the top.
        if (SettingsScroller.VerticalOffset >= SettingsScroller.ScrollableHeight - 2 && SettingsScroller.ScrollableHeight > 0) current = "App";
        foreach (var b in JumpLinks.Children.OfType<Button>())
        {
            bool on = (string)b.Tag == current;
            b.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            // An underline marks the current section, not just color and weight.
            b.BorderBrush = on ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : null;
            b.BorderThickness = new Thickness(0, 0, 0, on ? 2 : 0);
            b.CornerRadius = new CornerRadius(4, 4, 0, 0);
            AutomationProperties.SetItemStatus(b, on ? "Current section" : "");
        }
        _syncingPicker = true;
        SectionPicker.SelectedItem = SectionPicker.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current);
        _syncingPicker = false;
    }

    private static void Fill(ObservableCollection<OrderedRow> target, IEnumerable<(string key, string label)> rows, bool removable)
    {
        target.Clear();
        foreach (var (k, l) in rows) target.Add(new OrderedRow(k, l, target, removable));
    }

    private void OrderChanged(ObservableCollection<OrderedRow> list, Action<List<string>> apply)
    {
        foreach (var r in list) r.RefreshPosition();
        if (_loading) return;
        apply(list.Select(r => r.Key).ToList());
        App.Settings.Save();
    }

    private static void Select(ComboBox box, string tag)
        => box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.OrdinalIgnoreCase)) ?? box.Items.FirstOrDefault();

    private static string TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, SubModeBox)) UpdateSubModeDescription();
        if (_loading) return;
        S.SubtitleMode = Enum.Parse<SubtitleMode>(TagOf(SubModeBox));
        S.PreferFullSubtitles = PreferFullToggle.IsOn;
        S.PreferStyledSubtitles = PreferStyledToggle.IsOn;
        S.AvoidHearingImpaired = AvoidSdhToggle.IsOn;
        S.RememberSeriesTracks = RememberToggle.IsOn;

        S.AssOverride = Enum.Parse<AssOverride>(TagOf(AssOverrideBox));
        if (FontBox.SelectedItem is string font) S.SubtitleFont = font;
        S.SubtitleBackgroundBox = BoxToggle.IsOn;
        S.SubtitleBlendWithVideo = BlendToggle.IsOn;

        S.AutoDownloadSubtitles = AutoDownloadToggle.IsOn;
        S.UploadDownloadedSubtitles = UploadToggle.IsOn;
        S.JellyfinProviderEnabled = JellyfinProvToggle.IsOn;
        S.JimakuEnabled = JimakuToggle.IsOn;
        S.JimakuAnimeOnly = JimakuAnimeToggle.IsOn;
        S.OpenSubtitlesEnabled = OsToggle.IsOn;
        S.SubDlEnabled = SubDlToggle.IsOn;

        S.HardwareDecoding = TagOf(HwdecBox);
        S.Quality = Enum.Parse<QualityProfile>(TagOf(QualityBox));
        S.Deband = DebandToggle.IsOn;
        S.SmoothMotion = SmoothToggle.IsOn;
        S.StartFullscreen = FullscreenToggle.IsOn;
        S.AutoPlayNextEpisode = AutoNextToggle.IsOn;
        S.ShowSkipButtons = SkipButtonsToggle.IsOn;
        S.SkipIntro = Enum.Parse<SkipMode>(TagOf(SkipIntroBox));
        S.SkipRecap = Enum.Parse<SkipMode>(TagOf(SkipRecapBox));
        S.SkipCredits = Enum.Parse<SkipMode>(TagOf(SkipCreditsBox));
        S.SkipPreview = Enum.Parse<SkipMode>(TagOf(SkipPreviewBox));
        S.SkipAds = Enum.Parse<SkipMode>(TagOf(SkipAdsBox));
        S.DetectSegmentsFromChapters = ChapterDetectToggle.IsOn;

        S.Theme = Enum.Parse<AppTheme>(TagOf(ThemeBox));
        S.CheckForUpdates = UpdatesToggle.IsOn;
        App.Settings.Save();
    }

    private void FontBox_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(args.Text)) return;
        S.SubtitleFont = args.Text.Trim();
        App.Settings.Save();
    }

    private void Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue)) return;
        int v = (int)Math.Round(args.NewValue);
        if (sender == FontSizeBox) S.SubtitleFontSize = v;
        else if (sender == CacheBox) S.CacheMegabytes = v;
        else if (sender == SeekStepBox) S.SeekStepSeconds = v;
        else if (sender == CountdownBox) S.NextEpisodeCountdownSeconds = v;
        else if (sender == SkipDelayBox) S.SkipDelaySeconds = Math.Clamp(v, 1, 30);
        App.Settings.Save();
    }

    private void Slider_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        if (ReferenceEquals(sender, ScaleSlider)) S.SubtitleScale = Math.Round(e.NewValue, 2);
        else if (ReferenceEquals(sender, BorderSlider)) S.SubtitleBorderSize = Math.Round(e.NewValue, 1);
        else if (ReferenceEquals(sender, ShadowSlider)) S.SubtitleShadowOffset = Math.Round(e.NewValue, 1);
        else if (ReferenceEquals(sender, PosSlider)) S.SubtitlePosition = 100 - (int)e.NewValue;
        App.Settings.Save();
    }

    private void Secret_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not PasswordBox { Tag: string tag } box) return;
        string key = tag switch { "jimaku" => Secrets.JimakuKey, "oskey" => Secrets.OpenSubtitlesKey, "ospass" => Secrets.OpenSubtitlesPassword, _ => Secrets.SubDlKey };
        Secrets.Set(key, box.Password.Trim());
    }

    private void OsUser_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        S.OpenSubtitlesUsername = OsUserBox.Text.Trim();
        App.Settings.Save();
    }

    private void ExtraOptions_LostFocus(object sender, RoutedEventArgs e)
    {
        S.ExtraMpvOptions = ExtraOptionsBox.Text;
        App.Settings.Save();
    }

    private Dictionary<string, SeriesTrackMemory>? _clearedTracks;

    private void UpdateClearMemoryButton()
    {
        int n = S.SeriesTracks.Count;
        ClearMemoryButton.Content = _clearedTracks != null ? "Undo" : n == 0 ? "No saved choices" : n == 1 ? "Clear saved choices (1 series)" : $"Clear saved choices ({n} series)";
        ClearMemoryButton.IsEnabled = _clearedTracks != null || n > 0;
    }

    /// <summary>Clearing is instant but can be undone for a few seconds with the same button.</summary>
    private async void ClearMemory_Click(object sender, RoutedEventArgs e)
    {
        if (_clearedTracks != null)
        {
            foreach (var (k, v) in _clearedTracks) S.SeriesTracks[k] = v;
            _clearedTracks = null;
            App.Settings.Save();
            UpdateClearMemoryButton();
            return;
        }
        var snapshot = _clearedTracks = new Dictionary<string, SeriesTrackMemory>(S.SeriesTracks);
        S.SeriesTracks.Clear();
        App.Settings.Save();
        UpdateClearMemoryButton();
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (ReferenceEquals(_clearedTracks, snapshot)) { _clearedTracks = null; UpdateClearMemoryButton(); }
    }

    // ------------------------------------------------------------------ language pickers

    private void LangAdd_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var q = sender.Text.Trim();
        sender.ItemsSource = q.Length == 0 ? Languages.All.Select(l => l.Display).ToList()
            : Languages.All.Where(l => l.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Code3.StartsWith(q, StringComparison.OrdinalIgnoreCase) || l.Code2.Equals(q, StringComparison.OrdinalIgnoreCase))
                .Select(l => l.Display).ToList();
    }

    private void LangAdd_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) => AddLanguage(sender, args.SelectedItem as string);

    private void LangAdd_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => AddLanguage(sender, args.ChosenSuggestion as string ?? args.QueryText);

    private void AddLanguage(AutoSuggestBox box, string? text)
    {
        var feedback = (string)box.Tag == "audio" ? AudioLangFeedback : SubLangFeedback;
        void Say(string? message)
        {
            feedback.Text = message ?? "";
            feedback.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (string.IsNullOrWhiteSpace(text)) { Say(null); return; }
        var name = text.Contains('(') ? text[..text.IndexOf('(')].Trim() : text.Trim();
        var lang = Languages.Find(name) ?? Languages.Find(text.Trim());
        if (lang == null) { Say($"No language called “{text.Trim()}”. Pick one from the suggestions."); return; }
        var list = (string)box.Tag == "audio" ? _audio : _subs;
        if (list.Any(r => r.Key == lang.Code3)) { Say($"{lang.Name} is already in the list."); return; }
        list.Add(new OrderedRow(lang.Code3, lang.Name, list));
        box.Text = "";
        Say(null);
    }

    // ------------------------------------------------------------------ colors

    private static Color ParseColor(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        uint v = Convert.ToUInt32(hex, 16);
        return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    private static string ToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private void Color_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        bool text = (string)button.Tag == "text";
        var picker = new ColorPicker
        {
            Color = ParseColor(text ? S.SubtitleColor : S.SubtitleBorderColor),
            IsAlphaEnabled = true,
            IsMoreButtonVisible = true,
        };
        picker.ColorChanged += (_, args) =>
        {
            button.Background = new SolidColorBrush(args.NewColor);
            if (text) S.SubtitleColor = ToHex(args.NewColor); else S.SubtitleBorderColor = ToHex(args.NewColor);
            App.Settings.Save();
        };
        Popups.Themed(new Flyout { Content = picker }).ShowAt(button);
    }

    // ------------------------------------------------------------------ app

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        try
        {
            UpdateCard.Description = "Checking for updates and downloading any new version…";
            if (await App.Updates.CheckAsync() is string v)
            {
                var message = $"Winfin {v} will install the next time you open the app.";
                UpdateCard.Description = message;
                if (!IsLoaded) return;
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = App.Window.CurrentTheme,
                    Title = $"Winfin {v} is ready",
                    Content = message,
                    PrimaryButtonText = "Update and restart",
                    CloseButtonText = "Later",
                    DefaultButton = ContentDialogButton.Primary,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) App.Updates.Restart();
            }
            else UpdateCard.Description = $"Version {App.Version}. You're up to date.";
        }
        catch (Exception ex) { UpdateCard.Description = "Update check failed: " + ex.Message; }
        finally { CheckUpdatesButton.IsEnabled = true; }
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) => await ShellPage.SignOutAsync();

    private void OpenRepo_Click(object sender, RoutedEventArgs e)
        => Process.Start(new ProcessStartInfo("https://github.com/mcquenji/winfin") { UseShellExecute = true });

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
        => Process.Start(new ProcessStartInfo(Log.Directory_) { UseShellExecute = true });
}
