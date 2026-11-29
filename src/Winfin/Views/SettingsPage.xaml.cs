using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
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
    public event PropertyChangedEventHandler? PropertyChanged;
    public void RefreshPosition() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Position)));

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
        SettingsScroller.SizeChanged += (_, e) => SettingsHost.Width = e.NewSize.Width;
        AudioLangList.ItemsSource = _audio;
        SubLangList.ItemsSource = _subs;
        ProviderOrderList.ItemsSource = _providers;
        _audio.CollectionChanged += (_, _) => OrderChanged(_audio, l => S.AudioLanguages = l);
        _subs.CollectionChanged += (_, _) => OrderChanged(_subs, l => S.SubtitleLanguages = l);
        _providers.CollectionChanged += (_, _) => OrderChanged(_providers, l => S.ProviderOrder = l);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Load();
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_DROPDOWN") == "1")
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SubModeBox.IsDropDownOpen = true);
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_FLYOUT") == "1")
            ClearMemoryButton.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                Popups.Acrylic(new Flyout { Content = new TextBlock { Text = "Flyout test", Margin = new Thickness(40) } }).ShowAt(ClearMemoryButton));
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
        AutoIntroToggle.IsOn = S.AutoSkipIntro;
        AutoRecapToggle.IsOn = S.AutoSkipRecap;
        AutoCreditsToggle.IsOn = S.AutoSkipCredits;
        AutoPreviewToggle.IsOn = S.AutoSkipPreview;
        ChapterDetectToggle.IsOn = S.DetectSegmentsFromChapters;
        ExtraOptionsBox.Text = S.ExtraMpvOptions;

        Select(ThemeBox, S.Theme.ToString());
        UpdatesToggle.IsOn = S.CheckForUpdates;
        UpdateCard.Description = $"Version {App.Version}" + (App.Updates.IsPackaged ? "" : " (development build, updates disabled)");
        CheckUpdatesButton.IsEnabled = App.Updates.IsPackaged;
        AccountCard.Description = $"{S.UserName} on {S.ServerName} ({S.ServerUrl})";
        AboutCard.Description = $"Version {App.Version}";
        ClearMemoryButton.IsEnabled = S.SeriesTracks.Count > 0;
        _loading = false;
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
        S.AutoSkipIntro = AutoIntroToggle.IsOn;
        S.AutoSkipRecap = AutoRecapToggle.IsOn;
        S.AutoSkipCredits = AutoCreditsToggle.IsOn;
        S.AutoSkipPreview = AutoPreviewToggle.IsOn;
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

    private void ClearMemory_Click(object sender, RoutedEventArgs e)
    {
        S.SeriesTracks.Clear();
        App.Settings.Save();
        ClearMemoryButton.IsEnabled = false;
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
        if (string.IsNullOrWhiteSpace(text)) return;
        var name = text.Contains('(') ? text[..text.IndexOf('(')].Trim() : text.Trim();
        var lang = Languages.Find(name) ?? Languages.Find(text.Trim());
        if (lang == null) return;
        var list = (string)box.Tag == "audio" ? _audio : _subs;
        if (list.Any(r => r.Key == lang.Code3)) return;
        list.Add(new OrderedRow(lang.Code3, lang.Name, list));
        box.Text = "";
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
        Popups.Acrylic(new Flyout { Content = picker }).ShowAt(button);
    }

    // ------------------------------------------------------------------ app

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        try
        {
            if (await App.Updates.CheckAsync() is Version v)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = App.Window.CurrentTheme,
                    Title = $"Winfin {v.ToString(3)} is available",
                    Content = "Winfin will close, update and restart.",
                    PrimaryButtonText = "Update now",
                    CloseButtonText = "Later",
                    DefaultButton = ContentDialogButton.Primary,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) await App.Updates.InstallAsync();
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
