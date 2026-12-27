using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.Player;
using Winfin.Player.Mpv;
using Winfin.Subtitles;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class PlayerPage : Page
{
    private static AppSettings S => App.Settings.Current;
    private static readonly bool KeepControls = Environment.GetEnvironmentVariable("WINFIN_DEV_CONTROLS") == "1";
    private const long TicksPerSecond = 10_000_000;

    private MpvPlayer? _mpv;
    private MpvD3D11Renderer? _renderer;
    private MediaSession? _media;
    private bool? _mediaPlaying;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    // current item
    private BaseItemDto? _item;
    private MediaSourceInfo? _source;
    private string? _playSessionId;
    private string? _streamUrl;
    private CancellationTokenSource _itemCts = new();
    private bool _loading = true;
    private bool _fileLoaded;
    private bool _userChangedSubs;
    private bool _stopped = true;
    private readonly Dictionary<string, int> _externalSubIndex = new(StringComparer.OrdinalIgnoreCase);
    private List<MpvTrack> _tracks = [];
    private int _tracksVersion = -1;
    private List<Chapter> _chapters = [];
    private List<MediaSegmentDto> _segments = [];
    private readonly HashSet<string> _autoSkipped = new();
    /// <summary>Segments answered with "Don't skip" (also in _autoSkipped).</summary>
    private readonly HashSet<string> _skipDeclined = new();
    private BaseItemDto? _next, _prev;
    /// <summary>The collection being played through, if any (see LoadNeighboursAsync).</summary>
    private string? _collectionId;
    /// <summary>There can be a next / previous title: an episode, or a title played from a collection.</summary>
    private bool _inSequence;
    private DateTime _lastReport;
    private bool _lastPaused;

    // trickplay
    private TrickplayInfo? _trick;
    private int _trickWidth;
    private readonly Dictionary<int, BitmapImage> _trickTiles = new();

    // UI state
    private bool _dragging;
    private bool _suppressSlider;
    private DateTime _lastSeekSent;
    private DateTime _lastPointerMove = DateTime.UtcNow;
    private bool _controlsVisible = true;
    private double _userSubPos = 100; // the user's chosen sub-pos; the controls raise it temporarily
    private bool _cursorHidden;
    private bool _upNextDismissed;
    private DateTime? _upNextDeadline;
    private CancellationTokenSource? _toastCts;
    private int _flyoutsOpen;
    private bool _overlayKeyboardFocus;
    /// <summary>The pointer rests on the top or bottom bar: the controls stay up until it leaves.</summary>
    private bool _pointerOverControls;
    private bool? _shownPaused;
    private bool _compact;
    private bool _tiny;
    private double _lastKnownPos;
    private bool _volumeFromKeyboard, _subOptionsFromKeyboard;

    /// <summary>
    /// Narrow windows keep play, time, volume, audio, subtitles and fullscreen; speed and statistics move into a
    /// "More" menu, and below ~560 px the skip and episode buttons go too (keys still work).
    /// </summary>
    private void UpdateCompactLayout(double width)
    {
        bool compact = width < 820, tiny = width < 560;
        _compact = compact;
        _tiny = tiny;
        EndsAtText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SpeedButton.Visibility = StatsButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        MoreButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        SeekBackButton.Visibility = SeekForwardButton.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible;
        UpdateSequenceButtons();
    }

    private void UpdateSequenceButtons()
        => PrevButton.Visibility = NextButton.Visibility = _inSequence && !_tiny ? Visibility.Visible : Visibility.Collapsed;

    private string PrevLabel => _prev is { IsEpisode: false } ? "Previous in collection" : "Previous episode";
    private string NextLabel => _next is { IsEpisode: false } ? "Next in collection" : "Next episode";

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = NewMenu(MoreButton);
        if (_tiny)
        {
            void Item(string text, string glyph, string keys, Action action, bool enabled = true)
            {
                var it = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, KeyboardAcceleratorTextOverride = keys, IsEnabled = enabled };
                it.Click += (_, _) => action();
                menu.Items.Add(it);
            }
            Item("Back 10 seconds", "\uED3C", "", () => SeekRelative(-10));
            Item("Forward 30 seconds", "\uED3D", "", () => SeekRelative(30));
            if (_inSequence)
            {
                Item(PrevLabel, "\uE892", "P", () => _ = PlayNeighbourAsync(_prev), _prev != null);
                Item(NextLabel, "\uE893", "N", () => _ = PlayNeighbourAsync(_next), _next != null);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        var speed = new MenuFlyoutSubItem { Text = $"Playback speed ({SpeedText.Text})", Icon = new FontIcon { Glyph = "\uEC4A" } };
        foreach (var item in SpeedItems()) speed.Items.Add(item);
        menu.Items.Add(speed);
        var stats = new MenuFlyoutItem { Text = "Statistics", Icon = new FontIcon { Glyph = "\uE9D9" }, KeyboardAcceleratorTextOverride = "I" };
        stats.Click += Stats_Click;
        menu.Items.Add(stats);
        menu.ShowAt(MoreButton);
    }

    public PlayerPage()
    {
        InitializeComponent();
        _timer.Tick += Timer_Tick;
        // Keys are handled at the window's root while the player is open (see OnNavigatedTo), so shortcuts work
        // wherever keyboard focus sits in the window, not only while the page itself holds it.
        _keyHandler = new KeyEventHandler(Root_KeyDown);
        // Any click inside the player (video, controls) brings keyboard focus back to the player.
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => FocusPlayer()), true);
        Loaded += (_, _) => FocusPlayer();
        SeekSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _dragging = true), true);
        SeekSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekArea.SizeChanged += (_, _) => DrawChapters();
        BottomBar.SizeChanged += (_, _) => PlaceSkipHost(animate: false);
        Root.SizeChanged += (_, e) => { ApplySubPos(); UpdateCompactLayout(e.NewSize.Width); };
        // Keyboard users: tabbing into the controls (or the skip buttons, which may be hidden with them) shows them and
        // keeps them up while a control has focus.
        foreach (var controls in new FrameworkElement[] { Overlay, SkipHost })
        {
            controls.GotFocus += (_, e) =>
            {
                _overlayKeyboardFocus = e.OriginalSource is Control { FocusState: FocusState.Keyboard };
                if (_overlayKeyboardFocus) { _lastPointerMove = DateTime.UtcNow; SetControlsVisible(true); }
            };
            controls.LostFocus += (_, _) => _overlayKeyboardFocus = false;
        }
        // Hovering the skip buttons counts as using the controls too: the cursor stays visible over them.
        foreach (var bar in new FrameworkElement[] { BottomBar, TopBar, SkipHost })
        {
            bar.PointerEntered += (_, _) => _pointerOverControls = true;
            bar.PointerExited += (_, _) => { _pointerOverControls = false; _lastPointerMove = DateTime.UtcNow; };
        }
        Popups.Themed(VolumeFlyout);
        Popups.Themed(SubOptionsFlyout);
        VolumeFlyout.Opened += (_, _) => _flyoutsOpen++;
        VolumeFlyout.Opening += (_, _) =>
        {
            _volumeFromKeyboard = VolumeButton.FocusState == FocusState.Keyboard;
            SyncVolumeFlyout();
        };
        VolumeFlyout.Closed += (_, _) =>
        {
            _flyoutsOpen = Math.Max(0, _flyoutsOpen - 1);
            if (_volumeFromKeyboard) VolumeButton.Focus(FocusState.Keyboard); else FocusPlayer();
        };
        SubOptionsFlyout.Opened += (_, _) => _flyoutsOpen++;
        SubOptionsFlyout.Closed += (_, _) =>
        {
            _flyoutsOpen = Math.Max(0, _flyoutsOpen - 1);
            if (_subOptionsFromKeyboard) SubsButton.Focus(FocusState.Keyboard); else FocusPlayer();
        };
    }

    // =================================================================== lifecycle

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not PlayRequest req) return;
        _collectionId = req.CollectionId;
        App.Window.FullscreenChanged += OnFullscreenChanged;
        App.Window.Closed += Window_Closed;
        App.Window.Activated += Window_Activated;
        _keyRoot = App.Window.Content as UIElement;
        _keyRoot?.AddHandler(KeyDownEvent, _keyHandler, true);
        if (S.StartFullscreen && !App.DevBackground) App.Window.SetFullscreen(true);
        OnFullscreenChanged();

        try
        {
            CreatePlayer();
        }
        catch (Exception ex)
        {
            ShowError("The player couldn't start", ex.Message + (ex is DllNotFoundException ? "\nlibmpv-2.dll is missing." : ""), canRetry: false);
            return;
        }

        void Start()
        {
            try
            {
                _renderer = new MpvD3D11Renderer(_mpv!);
                _renderer.Attach(VideoPanel);
                Log.Info($"Renderer attached on {_renderer.AdapterName}");
            }
            catch (Exception ex)
            {
                Log.Error("Renderer init failed", ex);
                ShowError("Video output couldn't start", ex.Message + " Updating your graphics driver may help.", canRetry: false);
                return;
            }
            FocusPlayer();
            _timer.Start();
            if (!App.DevBackground) StartMediaSession();
            _ = StartItemAsync(req.Item, req.StartTicks, req.MediaSourceId);
        }

        if (VideoPanel.IsLoaded) Start();
        else VideoPanel.Loaded += (_, _) => Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Window.FullscreenChanged -= OnFullscreenChanged;
        App.Window.Closed -= Window_Closed;
        App.Window.Activated -= Window_Activated;
        _keyRoot?.RemoveHandler(KeyDownEvent, _keyHandler);
        _keyRoot = null;
        _timer.Stop();
        ShowCursor(true);
        _ = ReportStoppedAsync();
        Teardown();
        App.Window.SetTitleText("Winfin");
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        try { ReportStoppedAsync().Wait(1500); } catch { }
        Teardown();
    }

    /// <summary>
    /// Coming back to the window (Alt+Tab, a click, or the switch to/from full screen) gives keyboard focus back to
    /// the player, unless one of its own controls already has it.
    /// </summary>
    private void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => EnsurePlayerFocus());
    }

    private void Teardown()
    {
        _itemCts.Cancel();
        KeepAwake(false);
        if (_mpv != null)
        {
            S.Volume = _mpv.Volume;
            App.Settings.Save();
        }
        _media?.Dispose();
        _media = null;
        _renderer?.Dispose();
        _renderer = null;
        MpvD3D11Renderer.DetachPanel(VideoPanel);
        _mpv?.Dispose();
        _mpv = null;
    }

    private void CreatePlayer()
    {
        var mpv = new MpvPlayer();
        void O(string k, string v) => mpv.SetOption(k, v);

        O("vo", "libmpv");
        O("terminal", "no");
        O("msg-level", "all=warn");
        O("config", "no");
        O("idle", "yes");
        O("keep-open", "yes");
        O("input-default-bindings", "no");
        O("input-vo-keyboard", "no");
        O("osc", "no");
        O("osd-level", "0");
        O("ytdl", "no");
        O("load-console", "no");

        // Decoding: on our D3D11 device for zero-copy (d3d11va); falls back to software automatically.
        O("hwdec", S.HardwareDecoding switch { "auto" => "auto-safe", "" => "auto-safe", var h => h });
        if (S.Quality == QualityProfile.HighQuality) O("profile", "high-quality");
        else if (S.Quality == QualityProfile.Fast) O("profile", "fast");
        O("deband", S.Deband ? "yes" : "no");
        if (S.SmoothMotion)
        {
            O("video-sync", "display-resample");
            O("interpolation", "yes");
            O("tscale", "oversample");
            int hz = GetRefreshRate();
            if (hz > 0) O("display-fps-override", hz.ToString(CultureInfo.InvariantCulture));
        }

        // Network / cache: read ahead aggressively so a slow server never stalls playback.
        O("cache", "yes");
        O("demuxer-max-bytes", $"{Math.Clamp(S.CacheMegabytes, 64, 4096)}MiB");
        O("demuxer-max-back-bytes", "128MiB");
        O("demuxer-readahead-secs", S.ReadaheadSeconds.ToString(CultureInfo.InvariantCulture));
        O("cache-pause-initial", "no");
        O("network-timeout", "30");
        O("user-agent", $"Winfin/{App.Version}");
        O("http-header-fields", App.Client.MpvAuthHeader);

        // Subtitles (anime-friendly defaults)
        O("sub-auto", "no");
        O("audio-file-auto", "no");
        O("embeddedfonts", "yes");
        O("demuxer-mkv-subtitle-preroll", "yes");
        O("sub-ass-override", S.AssOverride switch { AssOverride.Keep => "no", AssOverride.Force => "force", _ => "scale" });
        O("sub-scale", S.SubtitleScale.ToString(CultureInfo.InvariantCulture));
        O("sub-font", S.SubtitleFont);
        O("sub-font-size", S.SubtitleFontSize.ToString(CultureInfo.InvariantCulture));
        O("sub-color", S.SubtitleColor);
        O("sub-border-color", S.SubtitleBorderColor);
        O("sub-border-size", S.SubtitleBorderSize.ToString(CultureInfo.InvariantCulture));
        O("sub-shadow-offset", S.SubtitleShadowOffset.ToString(CultureInfo.InvariantCulture));
        if (S.SubtitleBackgroundBox) { O("sub-border-style", "opaque-box"); O("sub-back-color", "#99000000"); }
        _userSubPos = Math.Clamp(S.SubtitlePosition, 50, 100);
        O("sub-pos", EffectiveSubPos().ToString(CultureInfo.InvariantCulture));
        O("blend-subtitles", S.SubtitleBlendWithVideo || S.SmoothMotion ? "video" : "no");
        O("sub-fix-timing", "no");
        O("alang", string.Join(',', S.AudioLanguages.Select(l => Languages.To2(l) is string c2 ? $"{l},{c2}" : l)));
        O("slang", string.Join(',', S.SubtitleLanguages.Select(l => Languages.To2(l) is string c2 ? $"{l},{c2}" : l)));

        O("volume", S.Volume.ToString(CultureInfo.InvariantCulture));
        O("volume-max", "150");
        O("screenshot-directory", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Winfin"));
        O("screenshot-template", "%F-%wH.%wM.%wS");

        foreach (var line in (S.ExtraMpvOptions ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq > 0) O(line[..eq].Trim().TrimStart('-'), line[(eq + 1)..].Trim());
        }

        if (Environment.GetEnvironmentVariable("WINFIN_DEV_MUTE") == "1") O("mute", "yes");
        mpv.Initialize();
        mpv.FileLoaded += () => DispatcherQueue.TryEnqueue(() => _ = OnFileLoadedAsync());
        mpv.EndFile += (reason, error) => DispatcherQueue.TryEnqueue(() => OnEndFile(reason, error));
        mpv.PlaybackRestart += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (_loading && _mpv != null) Log.Info($"Video: {_mpv.GetString("video-codec")} {_mpv.GetString("width")}x{_mpv.GetString("height")}, hwdec={_mpv.GetString("hwdec-current")}");
            _loading = false;
        });
        _mpv = mpv;
    }

    // =================================================================== item loading

    private BaseItemDto? _retryItem;

    private async Task StartItemAsync(BaseItemDto requested, long? startTicks, string? mediaSourceId)
    {
        if (_retryItem?.Id != requested.Id) _lastKnownPos = 0;
        _retryItem = requested;
        _itemCts.Cancel();
        _itemCts = new CancellationTokenSource();
        var ct = _itemCts.Token;
        _loading = true;
        _fileLoaded = false;
        _userChangedSubs = false;
        _upNextDismissed = false;
        _upNextDeadline = null;
        _autoSkipped.Clear();
        _skipDeclined.Clear();
        _externalSubIndex.Clear();
        _segments = [];
        _serverSegments = [];
        _dialogueFile = null;
        _segmentsLogged = null;
        _chapters = [];
        _trick = null;
        _trickTiles.Clear();
        _next = _prev = null;
        UpNextCard.Visibility = Visibility.Collapsed;
        SkipPanel.Visibility = Visibility.Collapsed;
        _countdownKey = null;
        ErrorPanel.Visibility = Visibility.Collapsed;
        ChapterCanvas.Children.Clear();

        try
        {
            var item = await App.Client.GetItemAsync(requested.Id, ct);
            _item = item;
            _ = DetectAnimeAsync(item, ct);
            UpdateTitle();

            var info = await App.Client.GetPlaybackInfoAsync(item.Id, mediaSourceId, startTicks ?? 0, ct);
            if (info.ErrorCode != null) throw new InvalidOperationException("Server refused playback: " + info.ErrorCode);
            _source = info.MediaSources.FirstOrDefault(m => m.Id == mediaSourceId) ?? info.MediaSources.FirstOrDefault()
                      ?? throw new InvalidOperationException("No playable media source.");
            _playSessionId = info.PlaySessionId;
            _streamUrl = App.Client.GetDirectStreamUrl(item.Id, _source, _playSessionId);

            long start = startTicks ?? ResumeTicks(item);
            var opts = new List<string>();
            if (start > 0) opts.Add("start=" + (start / (double)TicksPerSecond).ToString("0.###", CultureInfo.InvariantCulture));
            _mpv!.SetPropertySync("force-media-title", TitleFor(item));
            // keep-open pauses at the end of a file, and pause carries over to the next one: a new item always plays.
            _mpv.SetPropertySync("pause", "no");
            Log.Info($"Playing {item.Name} ({item.Id}) direct from {_source.Container}, start {start / TicksPerSecond}s");
            _mpv.Command("loadfile", _streamUrl, "replace", "-1", string.Join(',', opts));
            _stopped = false;

            SetupTrickplay(item);
            _ = LoadSegmentsAsync(item.Id, ct);
            _ = LoadNeighboursAsync(item, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Starting playback failed", ex);
            ShowError("Couldn't start this video", ex is System.Net.Http.HttpRequestException or JellyfinException
                ? "The server didn't respond. Check that it's running and this PC is online." : ex.Message, canRetry: true);
        }
    }

    private static long ResumeTicks(BaseItemDto item) => ItemViewModel.ResumeTicks(item);

    private static string TitleFor(BaseItemDto i) => i.IsEpisode ? $"{i.SeriesName} {ItemViewModel.EpisodeCode(i)} – {i.Name}" : i.Name ?? "";

    private void UpdateTitle()
    {
        if (_item == null) return;
        if (_item.IsEpisode)
        {
            TitleText.Text = _item.SeriesName ?? "";
            SubtitleText.Text = $"{ItemViewModel.EpisodeCode(_item)} · {_item.Name}";
        }
        else
        {
            TitleText.Text = _item.Name ?? "";
            SubtitleText.Text = _item.ProductionYear?.ToString() ?? "";
        }
        App.Window.SetTitleText(TitleFor(_item));
        _mediaPlaying = null;
        _media?.SetMetadata(TitleText.Text, SubtitleText.Text, App.Client.PrimaryImage(_item, 400) ?? App.Client.LandscapeImage(_item, 400));
    }

    private async Task OnFileLoadedAsync()
    {
        if (_mpv == null || _item == null || _source == null) return;
        _fileLoaded = true;
        ApplySubPos();
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_MENU") is { Length: > 0 } devMenu) _ = DevOpenMenuAsync(devMenu);
        else _ = DevSignalPlayingAsync();
        _mpv.SetProperty("force-media-title", TitleFor(_item));
        var ct = _itemCts.Token;
        var item = _item;
        var source = _source;

        // 1) Pick tracks right away from what's inside the file, so the file's own default
        //    (often "Signs & Songs") is never what you end up watching while the server is busy.
        _tracks = MpvTrack.ParseList(_mpv.GetString("track-list"));
        _chapters = Chapter.ParseList(_mpv.GetString("chapter-list"));
        if (_chapters.Count > 0) Log.Info("Chapters: " + string.Join(" | ", _chapters.Select(c => FormattableString.Invariant($"{c.Time:0} {c.Title}"))));
        DrawChapters();
        RebuildSegments();
        var audio = TrackSelector.PickAudio(_tracks, S, SeriesMemory());
        if (audio != null) _mpv.SetProperty("aid", audio.Id.ToString());
        ApplySubtitleSelection(audio, "embedded");
        _ = ReportStartAsync();

        // 2) Subtitles stored on the server: the server re-encodes every text subtitle when serving it, which can take
        //    many seconds per file. Fetch them in parallel (locally cached) and re-pick as each one arrives.
        var externals = source.MediaStreams.Where(m => m.Type == "Subtitle" && m.IsExternal).ToList();
        var started = DateTime.UtcNow;
        await Task.WhenAll(externals.Select(async s =>
        {
            try
            {
                string target = SubtitleCache.IsCacheable(s)
                    ? await SubtitleCache.GetAsync(App.Client, item.Id, source.Id!, s, ct)
                    : App.Client.GetSubtitleUrl(item.Id, source.Id!, s);
                if (ct.IsCancellationRequested || _mpv == null || _item != item) return;
                _externalSubIndex[target] = s.Index;
                // A meaningful title only (Jellyfin often reports names like "0" for downloaded files).
                var title = s.Title is { } t && t.Any(char.IsLetter) ? t : "";
                var mpv = _mpv;
                await Task.Run(() => mpv.CommandSync("sub-add", target, "auto", title, s.Language ?? ""), ct);
                if (ct.IsCancellationRequested || _mpv == null || _item != item) return;
                if (!_userChangedSubs) ApplySubtitleSelection(audio, "server");
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log.Warn($"Loading server subtitle {s.Index} ({s.Language}) failed: {e.Message}"); }
        }));
        if (ct.IsCancellationRequested || _mpv == null || _item != item) return;
        if (externals.Count > 0)
            Log.Info($"Loaded {externals.Count} server subtitle(s) in {(DateTime.UtcNow - started).TotalSeconds:0.0} s");

        RebuildSegments(); // server subtitles can confirm/deny intro and credits chapters
        _ = EnsureDialogueForDetectionAsync(item, source, ct);

        // Subtitles downloaded from the detail page that couldn't be saved to Jellyfin: load them for this session.
        var pending = App.Subtitles.LocalFor(item.Id);
        for (int i = 0; i < pending.Count; i++) AddSubtitle(pending[i], select: i == pending.Count - 1);
        if (pending.Count > 0) _userChangedSubs = true;

        // 3) Only now (everything known) decide whether anything needs downloading, so nothing gets downloaded twice.
        _tracks = MpvTrack.ParseList(_mpv.GetString("track-list"));
        _ = AutoDownloadSubtitlesAsync(audio, ct);
    }

    /// <summary>(Re)picks the subtitle track from the current track list according to the user's preferences.</summary>
    private void ApplySubtitleSelection(MpvTrack? audio, string stage)
    {
        if (_mpv == null) return;
        _tracks = MpvTrack.ParseList(_mpv.GetString("track-list"));
        var sub = TrackSelector.PickSubtitle(_tracks, audio, S, SeriesMemory());
        var want = sub != null ? sub.Id.ToString() : "no";
        if (_mpv.GetString("sid") == want) return;
        _mpv.SetPropertySync("sid", want);
        Log.Info($"Tracks ({stage}): {_tracks.Count(t => t.Type == "audio")} audio, {_tracks.Count(t => t.Type == "sub")} subs; audio={audio?.Label} sub={sub?.Label ?? "off"}");
    }

    private SeriesTrackMemory? SeriesMemory()
        => S.RememberSeriesTracks && _item?.SeriesId is string sid && S.SeriesTracks.TryGetValue(sid, out var m) ? m : null;

    private async Task AutoDownloadSubtitlesAsync(MpvTrack? audio, CancellationToken ct)
    {
        if (!S.AutoDownloadSubtitles || _item == null) return;
        var languages = TrackSelector.LanguagesToDownload(_tracks, audio, S);
        if (languages.Count == 0 || !App.Subtitles.Providers.Any(p => p.IsEnabled)) return;
        if (SeriesMemory()?.SubtitleLanguage == "off") return;
        try
        {
            var item = _item;
            var ctx = await App.Subtitles.CreateContextAsync(item, _source, _streamUrl, ct);
            SubtitleAttachResult? result = null;
            // Most preferred language first; fall back to the next one when nothing is found.
            foreach (var lang in languages)
            {
                Log.Info($"Auto subtitle download: searching {lang}");
                result = await App.Subtitles.AutoDownloadAsync(ctx, lang, ct);
                if (result != null || ct.IsCancellationRequested) break;
            }
            if (result == null || ct.IsCancellationRequested || _item != item) return;
            Log.Info($"Auto subtitle download: added {result.Language} from {result.Title}");
            // Only on this PC (not saved to Jellyfin): auto-download won't run for this item again this session, so
            // remember the file for the next time it plays.
            if (!result.UploadedToJellyfin) App.Subtitles.RememberLocal(item.Id, result);
            AddSubtitle(result, select: !_userChangedSubs);
            Toast($"Downloaded {Languages.DisplayName(result.Language)} subtitles ({result.Title})"
                  + (result.UploadedToJellyfin ? " and saved them to Jellyfin" : result.UploadError != null ? ". " + result.UploadError : ""));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn("Auto subtitle download failed: " + e.Message); }
    }

    private void AddSubtitle(SubtitleAttachResult r, bool select)
    {
        if (_mpv == null) return;
        _mpv.Command("sub-add", r.Source, select ? "select" : "auto", $"{Languages.DisplayName(r.Language)} ({r.Title})", r.Language);
    }

    private async Task LoadSegmentsAsync(string itemId, CancellationToken ct)
    {
        try { _serverSegments = await App.Client.GetMediaSegmentsAsync(itemId, ct); }
        catch { _serverSegments = []; }
        RebuildSegments();
    }

    private List<MediaSegmentDto> _serverSegments = [];

    /// <summary>
    /// Server media segments, completed with intro/credits/preview found from the file's chapters (or, without usable
    /// chapters, from gaps in the dialogue) for every type the server doesn't provide.
    /// </summary>
    private void RebuildSegments()
    {
        var segments = new List<MediaSegmentDto>(_serverSegments);
        if (S.DetectSegmentsFromChapters && _mpv != null)
        {
            double dur = _mpv.GetDouble("duration") ?? _mpv.Duration;
            var cues = DialogueCues();
            Func<double, double, int>? lines = cues == null ? null : (a, b) => cues.Count(c => c.Start >= a && c.Start < b);
            var detected = ChapterSegments.Detect(_chapters, dur, lines);
            if (cues != null)
                foreach (var d in ChapterSegments.DetectFromDialogue(cues, dur, _isAnime).Where(d => detected.All(x => x.Type != d.Type)))
                    detected.Add(d);
            foreach (var d in detected.Where(d => _serverSegments.All(s => s.Type != d.Type)))
                segments.Add(d);
            string summary = string.Join(", ", detected.Select(d => $"{d.Type} {d.StartTicks / TicksPerSecond}-{d.EndTicks / TicksPerSecond}s ({d.Id?.Split('-')[0]})"));
            if (summary != _segmentsLogged)
            {
                _segmentsLogged = summary;
                if (detected.Count > 0)
                    Log.Info("Detected segments: " + summary + (cues == null ? " (no dialogue subtitles to check against)" : $" (checked against {cues.Count} dialogue lines)"));
            }
        }
        _segments = segments;
    }

    private string? _segmentsLogged;
    private bool _isAnime;

    /// <summary>Anime (genre, AniDB/AniList ids or an "anime" folder) gets the full dialogue-based detection.</summary>
    private async Task DetectAnimeAsync(BaseItemDto item, CancellationToken ct)
    {
        _isAnime = SubtitleService.DetectAnime(item, null);
        if (_isAnime || item.SeriesId == null) return;
        try
        {
            var series = await App.Client.GetItemAsync(item.SeriesId, ct);
            if (ct.IsCancellationRequested || _item != item || !SubtitleService.DetectAnime(item, series)) return;
            _isAnime = true;
            RebuildSegments();
        }
        catch { }
    }
    private string? _dialogueFile;

    /// <summary>Dialogue lines from a local text subtitle (full dialogue, not signs), if one is available.</summary>
    private List<Cue>? DialogueCues()
    {
        var file = _tracks
            .Where(t => t.Type == "sub" && !t.IsSigns && !t.IsBitmap && t.ExternalFilename != null && File.Exists(t.ExternalFilename))
            .OrderByDescending(t => t.Selected)
            .Select(t => t.ExternalFilename!)
            .FirstOrDefault() ?? (_dialogueFile != null && File.Exists(_dialogueFile) ? _dialogueFile : null);
        if (file == null) return null;
        var cues = ChapterSegments.ReadCues(file);
        return cues.Count >= 20 ? cues : null;
    }

    /// <summary>
    /// Intro/credits detection without server segments works best with the dialogue timing. When no subtitle file is
    /// on this PC yet, fetch one embedded text track from the server in the background (cached for replays).
    /// </summary>
    private async Task EnsureDialogueForDetectionAsync(BaseItemDto item, MediaSourceInfo source, CancellationToken ct)
    {
        if (!S.DetectSegmentsFromChapters || DialogueCues() != null || source.Id == null) return;
        // Nothing to add when the server or the chapters already mark both.
        if (_segments.Any(s => s.Type == "Intro") && _segments.Any(s => s.Type == "Outro")) return;
        var stream = source.MediaStreams
            .Where(m => m.Type == "Subtitle" && !m.IsExternal && m.IsTextSubtitleStream && !m.IsForced && !MpvTrack.LooksLikeSigns(m.Title))
            .OrderByDescending(m => m.Codec is "ass" or "ssa") // fansub ASS keeps songs in their own styles
            .FirstOrDefault();
        if (stream == null) return;
        try
        {
            var path = await SubtitleCache.GetAsync(App.Client, item.Id, source.Id, stream, ct);
            if (ct.IsCancellationRequested || _item != item) return;
            _dialogueFile = path;
            RebuildSegments();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn("Fetching dialogue subtitles for intro/credits detection failed: " + e.Message); }
    }
    /// <summary>
    /// The previous / next title: the show's episodes in order, and in a collection its titles in the order its page
    /// lists them. A show in a collection plays its episodes first, then the collection goes on.
    /// </summary>
    private async Task LoadNeighboursAsync(BaseItemDto item, CancellationToken ct)
    {
        bool episode = item.IsEpisode && item.SeriesId != null;
        _inSequence = item.IsEpisode || _collectionId != null;
        UpdateSequenceButtons();
        BaseItemDto? prev = null, next = null;
        try
        {
            List<BaseItemDto> titles = [];
            if (_collectionId != null)
            {
                // Without the collection, a show still goes on with its own episodes.
                try { titles = await App.Client.GetCollectionItemsAsync(_collectionId, ct); }
                catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("Loading the collection being played failed: " + e.Message); }
            }
            int at = titles.FindIndex(t => t.Id == item.Id);
            if (at < 0 && episode)
            {
                var eps = (await App.Client.GetEpisodesAsync(item.SeriesId!, null, ct)).Items;
                int i = eps.FindIndex(e => e.Id == item.Id);
                if (i > 0) prev = eps[i - 1];
                if (i >= 0 && i + 1 < eps.Count) next = eps[i + 1];
                at = titles.FindIndex(t => t.Id == item.SeriesId || t.Id == item.SeasonId);
            }
            if (at >= 0)
            {
                for (int i = at - 1; i >= 0 && prev == null; i--)
                    if (!titles[i].IsCollection) prev = await Navigator.PlayableForAsync(titles[i], ct);
                for (int i = at + 1; i < titles.Count && next == null; i++)
                    if (!titles[i].IsCollection) next = await Navigator.PlayableForAsync(titles[i], ct);
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { Log.Warn("Finding the next title failed: " + e.Message); }
        if (ct.IsCancellationRequested) return;

        _prev = prev;
        _next = next;
        PrevButton.IsEnabled = _prev != null;
        NextButton.IsEnabled = _next != null;
        ToolTipService.SetToolTip(PrevButton, PrevLabel + " (P)");
        ToolTipService.SetToolTip(NextButton, NextLabel + " (N)");
        AutomationProperties.SetName(PrevButton, PrevLabel);
        AutomationProperties.SetName(NextButton, NextLabel);
        _media?.SetNavigation(_prev != null, _next != null);
        if (_next == null) return;

        UpNextTitle.Text = !_next.IsEpisode ? _next.Name ?? ""
            : _next.SeriesId == item.SeriesId ? $"{ItemViewModel.EpisodeCode(_next)} · {_next.Name}"
            : TitleFor(_next);
        // Warm the subtitle cache for the next title once the current one has settled.
        var nextId = _next.Id;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); await SubtitleCache.PrefetchAsync(App.Client, nextId, ct); }
            catch (OperationCanceledException) { }
        });
        var img = App.Client.LandscapeImage(_next, 400);
        UpNextImage.Source = img != null ? new BitmapImage(new Uri(img)) { DecodePixelWidth = 280 } : null;
    }

    // =================================================================== end of file / next

    private void OnEndFile(MpvEndFileReason reason, int error)
    {
        if (reason == MpvEndFileReason.Error)
        {
            ShowError("Playback stopped", $"The video couldn't be read ({MpvNative.Error(error)}). The connection may have dropped, or the file is in a format this player can't decode.", canRetry: true);
        }
    }

    private async Task PlayNeighbourAsync(BaseItemDto? target)
    {
        if (target == null) return;
        await ReportStoppedAsync();
        await StartItemAsync(target, null, null);
    }

    private void HandleEof()
    {
        if (_stopped || !_fileLoaded) return;
        if (_next != null && S.AutoPlayNextEpisode && !_upNextDismissed)
        {
            _ = PlayNeighbourAsync(_next);
        }
        else if (_next == null)
        {
            _ = ReportStoppedAsync();
            App.Window.ClosePlayer();
        }
    }

    // =================================================================== reporting

    private PlaybackProgressInfo ProgressInfo(string? evt = null)
    {
        var mpv = _mpv;
        return new PlaybackProgressInfo
        {
            ItemId = _item?.Id ?? "",
            MediaSourceId = _source?.Id,
            PlaySessionId = _playSessionId,
            PositionTicks = mpv != null ? (long)(mpv.TimePos * TicksPerSecond) : null,
            IsPaused = mpv?.Paused ?? false,
            IsMuted = mpv?.Muted ?? false,
            VolumeLevel = mpv != null ? (int)Math.Min(100, mpv.Volume) : null,
            AudioStreamIndex = JellyfinIndex(mpv?.Aid, "audio"),
            SubtitleStreamIndex = JellyfinIndex(mpv?.Sid, "sub") ?? -1,
            PlaybackRate = (float)(mpv?.Speed ?? 1),
            EventName = evt,
        };
    }

    private int? JellyfinIndex(string? mpvId, string type)
    {
        if (mpvId == null || !long.TryParse(mpvId, out var id)) return null;
        var t = _tracks.FirstOrDefault(x => x.Id == id && x.Type == type);
        if (t == null) return null;
        if (t.External) return t.ExternalFilename != null && _externalSubIndex.TryGetValue(t.ExternalFilename, out var idx) ? idx : null;
        // Jellyfin lists external streams first, so embedded indices are ffprobe indices shifted by the external count.
        int externalCount = _source?.MediaStreams.Count(m => m.IsExternal) ?? 0;
        return t.FfIndex is int ff ? ff + externalCount : null;
    }

    /// <summary>WINFIN_DEV_NOREPORT=1: test runs that must not change the watch state on the server.</summary>
    private static readonly bool NoReports = Environment.GetEnvironmentVariable("WINFIN_DEV_NOREPORT") == "1";

    private async Task ReportStartAsync()
    {
        _lastReport = DateTime.UtcNow;
        if (NoReports) return;
        try { await App.Client.ReportPlaybackStartAsync(ProgressInfo()); } catch (Exception e) { Log.Warn("Report start failed: " + e.Message); }
    }

    private async Task ReportProgressAsync(string? evt = null)
    {
        _lastReport = DateTime.UtcNow;
        if (_stopped || !_fileLoaded || NoReports) return;
        try { await App.Client.ReportPlaybackProgressAsync(ProgressInfo(evt)); } catch { }
    }

    private async Task ReportStoppedAsync()
    {
        if (_stopped || _item == null) return;
        _stopped = true;
        if (NoReports) return;
        var info = ProgressInfo();
        if (_mpv is { } mpv && (mpv.EofReached || (mpv.Duration > 0 && mpv.TimePos >= mpv.Duration - 1)))
            info.PositionTicks = (long)(mpv.Duration * TicksPerSecond);
        // Not resuming on the UI thread: closing the window waits for this report on that thread.
        try { await App.Client.ReportPlaybackStoppedAsync(info).ConfigureAwait(false); }
        catch (Exception e) { Log.Warn("Report stop failed: " + e.Message); }
        // The server now has the new position / watched state: pages behind the player refresh theirs.
        App.Window.DispatcherQueue.TryEnqueue(App.Window.NotifyPlaybackReported);
    }

    // =================================================================== UI tick

    private void Timer_Tick(object? sender, object e)
    {
        var mpv = _mpv;
        if (mpv == null) return;

        double pos = mpv.TimePos, dur = mpv.Duration;
        BufferingRing.IsActive = _loading || mpv.PausedForCache;
        BufferingRing.Visibility = BufferingRing.IsActive ? Visibility.Visible : Visibility.Collapsed;
        if (_shownPaused != mpv.Paused)
        {
            _shownPaused = mpv.Paused;
            PlayPauseIcon.Glyph = mpv.Paused ? "" : "";
            var label = mpv.Paused ? "Play" : "Pause";
            ToolTipService.SetToolTip(PlayPauseButton, label + " (Space)");
            AutomationProperties.SetName(PlayPauseButton, label);
        }
        VolumeIcon.Glyph = mpv.Muted ? "" : mpv.Volume < 1 ? "" : mpv.Volume < 34 ? "" : mpv.Volume < 67 ? "" : "";
        SpeedText.Text = mpv.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "×";
        if (_media != null && _fileLoaded)
        {
            bool playing = !mpv.Paused;
            if (_mediaPlaying != playing) { _mediaPlaying = playing; _media.SetState(playing); _media.SetTimeline(pos, dur, force: true); }
            else _media.SetTimeline(pos, dur);
        }

        if (dur > 0)
        {
            if (!_dragging)
            {
                _suppressSlider = true;
                SeekSlider.Maximum = dur;
                SeekSlider.Value = Math.Clamp(pos, 0, dur);
                _suppressSlider = false;
            }
            TimeText.Text = $"{Fmt(pos)} / {Fmt(dur)}";
            var remaining = TimeSpan.FromSeconds(Math.Max(0, dur - pos) / Math.Max(0.1, mpv.Speed));
            EndsAtText.Text = "Ends at " + DateTime.Now.Add(remaining).ToShortTimeString();
        }

        if (mpv.TracksVersion != _tracksVersion)
        {
            _tracksVersion = mpv.TracksVersion;
            _tracks = MpvTrack.ParseList(mpv.TrackListJson);
            var chapters = Chapter.ParseList(mpv.ChapterListJson);
            if (chapters.Count != _chapters.Count) { _chapters = chapters; DrawChapters(); RebuildSegments(); }
        }

        if (pos > 1) _lastKnownPos = pos;
        if (dur > 0 && Math.Abs(dur - _drawnDuration) > 0.5) DrawChapters(); // the duration arrived after the chapters
        UpdateSegments(pos, dur);

        // Keep the screen on (no screen saver, no display sleep) while a video is actually playing.
        KeepAwake(_fileLoaded && !_stopped && !mpv.Paused && !mpv.IdleActive);

        if (_fileLoaded && !_stopped)
        {
            if (mpv.Paused != _lastPaused) { _lastPaused = mpv.Paused; _ = ReportProgressAsync(mpv.Paused ? "Pause" : "Unpause"); }
            else if (DateTime.UtcNow - _lastReport > TimeSpan.FromSeconds(10)) _ = ReportProgressAsync("TimeUpdate");
            if (mpv.EofReached) HandleEof();
        }

        // Auto-hide controls + cursor.
        bool shouldHide = !KeepControls && !mpv.Paused && _fileLoaded && _flyoutsOpen == 0 && !_dragging && !_overlayKeyboardFocus && !_pointerOverControls
                          && DateTime.UtcNow - _lastPointerMove > TimeSpan.FromSeconds(3) && UpNextCard.Visibility != Visibility.Visible;
        SetControlsVisible(!shouldHide);
    }

    private static string Fmt(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private void SetControlsVisible(bool visible)
    {
        if (visible == _controlsVisible) return;
        _controlsVisible = visible;
        if (visible) { FadeOutStoryboard.Stop(); FadeInStoryboard.Begin(); Overlay.IsHitTestVisible = true; }
        else { FadeInStoryboard.Stop(); FadeOutStoryboard.Begin(); Overlay.IsHitTestVisible = false; PreviewBox.Visibility = Visibility.Collapsed; }
        ShowCursor(visible);
        ApplySubPos();
        UpdateSkipPanelVisible();
        PlaceSkipHost(animate: true);
    }

    private Storyboard? _skipHostSlide;

    /// <summary>
    /// The skip buttons and up-next card stay on screen when the controls hide: right above the bottom bar while it
    /// shows (as before), lower down in the picture while it's hidden, sliding between the two. After "Don't skip" the
    /// skip button hides with the controls instead, in place.
    /// </summary>
    private void PlaceSkipHost(bool animate)
    {
        double y = _controlsVisible || _skipWithControls ? -Math.Max(0, BottomBar.ActualHeight + 12 - SkipHost.Margin.Bottom) : 0;
        _skipHostSlide?.Stop();
        if (!animate) { SkipHostShift.Y = y; return; }
        var slide = new DoubleAnimation
        {
            From = SkipHostShift.Y,
            To = y,
            Duration = TimeSpan.FromMilliseconds(_controlsVisible ? 150 : 300),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(slide, SkipHostShift);
        Storyboard.SetTargetProperty(slide, "Y");
        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Completed += (_, _) => SkipHostShift.Y = y;
        _skipHostSlide = storyboard;
        storyboard.Begin();
    }

    /// <summary>The segment on screen was answered with "Don't skip": its skip button comes and goes with the controls.</summary>
    private bool _skipWithControls;

    private void UpdateSkipPanelVisible()
    {
        bool visible = _controlsVisible || !_skipWithControls;
        SkipPanel.Opacity = visible ? 1 : 0; // fades, see OpacityTransition
        SkipPanel.IsHitTestVisible = visible;
    }

    /// <summary>
    /// Dialogue sits above the seek bar while the controls are shown and drops back when they hide. libass only
    /// moves unpositioned lines, so signs and typesetting stay where the subtitle file puts them.
    /// </summary>
    private double EffectiveSubPos()
    {
        double raise = 0;
        if (_controlsVisible && Root.ActualHeight > 0)
        {
            // The visible part of the bottom bar (its top padding is only the fade-in gradient).
            double controls = BottomBar.ActualHeight - BottomBar.Padding.Top;
            raise = Math.Clamp(controls / Root.ActualHeight * 100, 0, 30);
        }
        return Math.Round(Math.Max(0, _userSubPos - raise));
    }

    private void ApplySubPos() => _mpv?.SetProperty("sub-pos", EffectiveSubPos());

    private void StartMediaSession()
    {
        try
        {
            var m = new MediaSession();
            void Ui(Action a) => DispatcherQueue.TryEnqueue(() => { if (_mpv != null) a(); });
            m.PlayRequested += () => Ui(() => _mpv!.SetProperty("pause", false));
            m.PauseRequested += () => Ui(() => _mpv!.SetProperty("pause", true));
            m.StopRequested += () => Ui(() => App.Window.ClosePlayer());
            m.NextRequested += () => Ui(() => _ = PlayNeighbourAsync(_next));
            m.PreviousRequested += () => Ui(() => _ = PlayNeighbourAsync(_prev));
            m.SeekRelativeRequested += s => Ui(() => SeekRelative(s));
            m.SeekToRequested += t => Ui(() => SeekTo(t.TotalSeconds));
            _media = m;
        }
        catch (Exception e) { Log.Warn("Windows media controls unavailable: " + e.Message); }
    }

    private bool _focusLogged, _islandFocusLogged;
    private readonly KeyEventHandler _keyHandler;
    private UIElement? _keyRoot;

    /// <summary>Gives the player keyboard focus so shortcuts work (unless a text box inside a dialog has it).</summary>
    private void FocusPlayer()
    {
        if (_flyoutsOpen > 0) return;
        EnsureWindowKeyboardFocus();
        bool ok = Focus(FocusState.Programmatic);
        if (!_focusLogged) { _focusLogged = true; Log.Info($"Player keyboard focus: {(ok ? "ok" : "failed")}"); }
    }

    /// <summary>Focuses the player unless keyboard focus is already on it or one of its controls.</summary>
    private void EnsurePlayerFocus()
    {
        if (_mpv == null || XamlRoot == null || _flyoutsOpen > 0) return;
        EnsureWindowKeyboardFocus();
        for (var d = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, this)) return;
        FocusPlayer();
    }

    /// <summary>
    /// XAML can report the player as focused while Windows delivers keystrokes to another part of the window (this
    /// happens around the switch to full screen, when the title bar that held focus disappears). Take the window's
    /// keyboard focus back for the content, but only while this window is the active one.
    /// </summary>
    private void EnsureWindowKeyboardFocus()
    {
        try
        {
            if (XamlRoot?.ContentIsland is not { } island) return;
            if (GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(App.Window)) return;
            var focus = InputFocusController.GetForIsland(island);
            if (focus.HasFocus) return;
            bool ok = focus.TrySetFocus();
            if (!_islandFocusLogged) { _islandFocusLogged = true; Log.Info($"Player: window keyboard focus was elsewhere, restored: {ok}"); }
        }
        catch (Exception e) { Log.Warn("Restoring keyboard focus failed: " + e.Message); }
    }

    private bool _keepingAwake;

    /// <summary>Stops the screen saver and display sleep while on (what mpv's own window does while playing).</summary>
    private void KeepAwake(bool on)
    {
        if (on == _keepingAwake) return;
        _keepingAwake = on;
        // ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED, or ES_CONTINUOUS alone to clear it again.
        // Applies to the calling thread, so always called on the UI thread.
        SetThreadExecutionState(on ? 0x80000003u : 0x80000000u);
    }

    private bool _syncingVolume;

    /// <summary>The volume flyout opens on the current volume and mute state.</summary>
    private void SyncVolumeFlyout()
    {
        if (_mpv == null) return;
        _syncingVolume = true;
        VolumeSlider.Value = Math.Round(_mpv.GetDouble("volume") ?? _mpv.Volume);
        MuteToggle.IsChecked = _mpv.GetString("mute") == "yes";
        _syncingVolume = false;
        UpdateMuteToggle();
    }

    private void UpdateMuteToggle()
    {
        bool muted = MuteToggle.IsChecked == true;
        MuteIcon.Glyph = muted ? "" : "";
        var label = muted ? "Unmute" : "Mute";
        ToolTipService.SetToolTip(MuteToggle, label + " (M)");
        AutomationProperties.SetName(MuteToggle, label);
        VolumeSlider.Opacity = muted ? 0.5 : 1;
    }

    private void ShowCursor(bool show)
    {
        if (show == !_cursorHidden) return;
        _cursorHidden = !show;
        // WinUI owns the cursor: Win32 ShowCursor has no effect, so swap in a fully transparent cursor instead.
        ProtectedCursor = show ? null : BlankCursor.Value;
        // WinUI applies ProtectedCursor on the next mouse event; hide it right now as well.
        if (!show && _blankHCursor != 0) SetCursor(_blankHCursor);
    }

    // =================================================================== segments / up next

    private static string SegmentLabel(string? type) => type switch
    {
        "Intro" => "Skip intro",
        "Outro" => "Skip credits",
        "Recap" => "Skip recap",
        "Preview" => "Skip preview",
        "Commercial" => "Skip ad",
        _ => "Skip",
    };

    private static string SkippedLabel(string? type) => type switch
    {
        "Intro" => "Skipped intro",
        "Outro" => "Skipped credits",
        "Recap" => "Skipped recap",
        "Preview" => "Skipped preview",
        "Commercial" => "Skipped ad",
        _ => "Skipped",
    };

    private static SkipMode ModeFor(string? type) => type switch
    {
        "Intro" => S.SkipIntro,
        "Outro" => S.SkipCredits,
        "Recap" => S.SkipRecap,
        "Preview" => S.SkipPreview,
        "Commercial" => S.SkipAds,
        _ => SkipMode.Off,
    };

    private static string SegmentKey(MediaSegmentDto s) => s.Id ?? $"{s.Type}{s.StartTicks}";

    /// <summary>
    /// Where the episode's ending starts: credits that run to the end (or straight into a preview that does), else a
    /// preview at the very end. Credits followed by more of the episode (a post-credits scene) aren't the ending:
    /// those are skipped like any other segment, so nothing after them is lost.
    /// </summary>
    private long? EndingStartTicks(double dur)
    {
        long nearEnd = (long)((dur - 10) * TicksPerSecond);
        var preview = _segments.Where(s => s.Type == "Preview" && s.EndTicks >= nearEnd).MinBy(s => s.StartTicks);
        long reach = (preview?.StartTicks ?? nearEnd) - 2 * TicksPerSecond;
        var credits = _segments.Where(s => s.Type == "Outro" && s.EndTicks >= reach).MinBy(s => s.StartTicks);
        long? start = credits?.StartTicks ?? preview?.StartTicks;
        // Something marked as the ending in the first half is a misdetection: never cut an episode short for it.
        return start is long t && t >= dur * TicksPerSecond / 2 ? t : null;
    }

    private string? _countdownKey;
    private double _countdownLeft;
    private DateTime _lastSegmentTick;

    private void UpdateSegments(double pos, double dur)
    {
        if (!_fileLoaded || _mpv == null) return;
        var now = DateTime.UtcNow;
        double elapsed = Math.Clamp((now - _lastSegmentTick).TotalSeconds, 0, 1);
        _lastSegmentTick = now;
        long ticks = (long)(pos * TicksPerSecond);
        long? ending = dur > 0 ? EndingStartTicks(dur) : null;
        bool upNext = _next != null && S.AutoPlayNextEpisode && !_upNextDismissed && dur > 0;

        // Credits that end the episode follow the credits setting like any other segment, and skipping them goes on
        // to the next episode. With credits set to Off, the up-next card counts down from their start instead. After
        // "Don't skip", it waits for the last seconds.
        var endingCredits = ending is long endingStart ? _segments.FirstOrDefault(s => s.Type == "Outro" && s.StartTicks == endingStart) : null;
        bool creditsByCard = endingCredits == null || ModeFor("Outro") == SkipMode.Off;
        bool creditsWatched = endingCredits != null && _autoSkipped.Contains(SegmentKey(endingCredits));
        double? upNextAt = !upNext ? null
            : ending is long e && creditsByCard && !creditsWatched ? e / (double)TicksPerSecond
            : dur - Math.Max(S.NextEpisodeCountdownSeconds, 1);
        bool upNextShown = upNextAt is double at && pos >= at;

        // While the up-next card shows, it's the only countdown on screen.
        var seg = upNextShown ? null : _segments.FirstOrDefault(s => ticks >= s.StartTicks && ticks < s.EndTicks - TicksPerSecond);
        string? key = seg != null ? SegmentKey(seg) : null;
        if (key != _countdownKey) _countdownKey = null; // left the segment the countdown was for

        bool show = false, counting = false;
        if (seg != null && key != null)
        {
            // Skipped once (or the countdown was cancelled): from then on only the button, e.g. after seeking back.
            var mode = _autoSkipped.Contains(key) ? SkipMode.Off : ModeFor(seg.Type);
            if (mode == SkipMode.On) SkipSegment(seg, automatic: true);
            else if (mode == SkipMode.Delayed)
            {
                if (_countdownKey != key) { _countdownKey = key; _countdownLeft = Math.Max(1, S.SkipDelaySeconds); }
                // Only while the picture actually plays: not while paused, loading or buffering.
                else if (!_mpv.Paused && !_mpv.PausedForCache && !_loading) _countdownLeft -= elapsed;
                if (_countdownLeft <= 0) SkipSegment(seg, automatic: true);
                else show = counting = true;
            }
            else show = S.ShowSkipButtons;
        }

        if (show && seg != null)
        {
            var label = SegmentLabel(seg.Type);
            SkipButton.Tag = seg;
            if (counting)
            {
                int left = (int)Math.Ceiling(_countdownLeft);
                SkipText.Text = $"{label} · {left} s";
                SkipProgress.Value = 1 - _countdownLeft / Math.Max(1, S.SkipDelaySeconds);
                AutomationProperties.SetName(SkipButton, $"{label} now. Skipping automatically in {left} seconds");
            }
            else
            {
                SkipText.Text = label;
                AutomationProperties.SetName(SkipButton, label);
            }
        }
        bool withControls = show && key != null && _skipDeclined.Contains(key);
        if (withControls != _skipWithControls)
        {
            _skipWithControls = withControls;
            UpdateSkipPanelVisible();
            PlaceSkipHost(animate: false);
        }
        SkipProgress.Visibility = SkipCancelButton.Visibility = counting ? Visibility.Visible : Visibility.Collapsed;
        SkipPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        // Up next card: from the start of the ending (credits / preview), or in the final seconds.
        if (upNext)
        {
            if (upNextShown)
            {
                if (UpNextCard.Visibility != Visibility.Visible)
                {
                    UpNextCard.Visibility = Visibility.Visible;
                    _upNextDeadline = DateTime.UtcNow.AddSeconds(Math.Min(S.NextEpisodeCountdownSeconds, Math.Max(1, dur - pos)));
                }
                var left = (_upNextDeadline!.Value - DateTime.UtcNow).TotalSeconds;
                UpNextLabel.Text = left > 0 ? $"Up next in {Math.Ceiling(left)} s" : "Up next";
                if (left <= 0 && !_mpv.Paused) { _upNextDismissed = true; _ = PlayNeighbourAsync(_next); }
            }
            else UpNextCard.Visibility = Visibility.Collapsed;
        }
        else UpNextCard.Visibility = Visibility.Collapsed;
    }

    private void SkipSegment(MediaSegmentDto seg, bool automatic)
    {
        _autoSkipped.Add(SegmentKey(seg));
        _countdownKey = null;
        if (automatic) Toast(SkippedLabel(seg.Type));
        // Credits that end the episode (only a preview after them), with the next one queued: on to that episode.
        if (seg.Type == "Outro" && _next != null && S.AutoPlayNextEpisode && _mpv is { Duration: > 0 } mpv && EndingStartTicks(mpv.Duration) == seg.StartTicks)
        {
            _upNextDismissed = true;
            _ = PlayNeighbourAsync(_next);
            return;
        }
        SeekTo(seg.EndTicks / (double)TicksPerSecond);
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (SkipButton.Tag is MediaSegmentDto seg) SkipSegment(seg, automatic: false);
    }

    /// <summary>"Don't skip": this segment plays; the button for skipping it by hand shows along with the controls.</summary>
    private void SkipCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_countdownKey != null) { _autoSkipped.Add(_countdownKey); _skipDeclined.Add(_countdownKey); }
        _countdownKey = null;
        // This button goes away under the pointer (or the keyboard focus), which must not keep the controls up. Touch
        // can press it while they're hidden: show them once more, so the skip button is seen to leave with them.
        _pointerOverControls = false;
        _lastPointerMove = DateTime.UtcNow;
        SetControlsVisible(true);
        FocusPlayer();
        Toast("Not skipping");
    }
    private void UpNextPlay_Click(object sender, RoutedEventArgs e) => _ = PlayNeighbourAsync(_next);

    private void UpNextHide_Click(object sender, RoutedEventArgs e)
    {
        _upNextDismissed = true;
        UpNextCard.Visibility = Visibility.Collapsed;
    }

    // =================================================================== seeking & trickplay

    private void SeekTo(double seconds, bool exact = true)
    {
        _mpv?.Command("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), exact ? "absolute+exact" : "absolute+keyframes");
        _lastReport = DateTime.MinValue; // report soon after seeking
    }

    private void SeekRelative(double seconds) => _mpv?.Command("seek", seconds.ToString(CultureInfo.InvariantCulture), "relative+exact");

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSlider) return;
        if (_dragging)
        {
            ShowPreview(e.NewValue);
            if (DateTime.UtcNow - _lastSeekSent > TimeSpan.FromMilliseconds(120))
            {
                _lastSeekSent = DateTime.UtcNow;
                SeekTo(e.NewValue, exact: false);
            }
        }
        else SeekTo(e.NewValue);
    }

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        SeekTo(SeekSlider.Value);
        PreviewBox.Visibility = Visibility.Collapsed;
    }

    private void SeekSlider_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging || SeekSlider.Maximum <= 1) return;
        var x = e.GetCurrentPoint(SeekSlider).Position.X;
        double usable = Math.Max(1, SeekSlider.ActualWidth - 20);
        double frac = Math.Clamp((x - 10) / usable, 0, 1);
        ShowPreview(frac * SeekSlider.Maximum);
    }

    private void SeekSlider_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) PreviewBox.Visibility = Visibility.Collapsed;
    }

    private void SetupTrickplay(BaseItemDto item)
    {
        _trick = null;
        if (_source?.Id == null || item.Trickplay == null || !item.Trickplay.TryGetValue(_source.Id, out var byWidth) || byWidth.Count == 0)
        {
            PreviewClip.Visibility = Visibility.Collapsed;
            return;
        }
        var choice = byWidth.OrderBy(kv => Math.Abs(kv.Value.Width - 320)).First();
        _trick = choice.Value;
        _trickWidth = choice.Value.Width;
        PreviewClip.Visibility = Visibility.Visible;
        double scale = 240.0 / _trick.Width;
        PreviewClip.Width = 240;
        PreviewClip.Height = Math.Round(_trick.Height * scale);
        PreviewClip.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, PreviewClip.Width, PreviewClip.Height) };
        PreviewImage.Width = _trick.Width * _trick.TileWidth * scale;
        PreviewImage.Height = _trick.Height * _trick.TileHeight * scale;
        PreviewImage.Stretch = Stretch.Fill;
    }

    private void ShowPreview(double seconds)
    {
        PreviewTime.Text = Fmt(seconds);
        var chapter = _chapters.LastOrDefault(c => c.Time <= seconds);
        PreviewChapter.Text = chapter?.Title ?? "";
        PreviewChapter.Visibility = string.IsNullOrEmpty(PreviewChapter.Text) ? Visibility.Collapsed : Visibility.Visible;

        if (_trick is { } t && _item != null && _source?.Id != null && t.Interval > 0)
        {
            int perTile = Math.Max(1, t.TileWidth * t.TileHeight);
            int index = Math.Min(Math.Max(0, t.ThumbnailCount - 1), (int)(seconds * 1000 / t.Interval));
            int tile = index / perTile, within = index % perTile;
            if (!_trickTiles.TryGetValue(tile, out var bmp))
            {
                bmp = new BitmapImage(new Uri(App.Client.GetTrickplayTileUrl(_item.Id, _source.Id, _trickWidth, tile)));
                _trickTiles[tile] = bmp;
            }
            PreviewImage.Source = bmp;
            double scale = PreviewClip.Width / t.Width;
            Canvas.SetLeft(PreviewImage, -(within % t.TileWidth) * t.Width * scale);
            Canvas.SetTop(PreviewImage, -(within / t.TileWidth) * t.Height * scale);
        }

        PreviewBox.Visibility = Visibility.Visible;
        PreviewBox.UpdateLayout();
        double frac = SeekSlider.Maximum > 0 ? seconds / SeekSlider.Maximum : 0;
        double x = 10 + frac * Math.Max(1, SeekSlider.ActualWidth - 20);
        double w = PreviewBox.ActualWidth;
        Canvas.SetLeft(PreviewBox, Math.Clamp(x - w / 2, 0, Math.Max(0, SeekArea.ActualWidth - w)));
        Canvas.SetTop(PreviewBox, -PreviewBox.ActualHeight - 8);
    }

    private double _drawnDuration;

    private void DrawChapters()
    {
        ChapterCanvas.Children.Clear();
        double dur = _mpv?.GetDouble("duration") ?? 0;
        _drawnDuration = dur;
        if (dur <= 0 || _chapters.Count < 2) return;
        double width = Math.Max(1, SeekArea.ActualWidth - 20);
        foreach (var c in _chapters.Skip(1))
        {
            var tick = new Rectangle { Width = 2, Height = 8, Fill = new SolidColorBrush(Microsoft.UI.Colors.White) { Opacity = 0.7 } };
            Canvas.SetLeft(tick, c.Time / dur * width - 1);
            Canvas.SetTop(tick, -2);
            ChapterCanvas.Children.Add(tick);
        }
    }

    // =================================================================== transport buttons

    private void TogglePause() => _mpv?.Command("cycle", "pause");
    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePause();
    private void SeekBack_Click(object sender, RoutedEventArgs e) => SeekRelative(-10);
    private void SeekForward_Click(object sender, RoutedEventArgs e) => SeekRelative(30);
    private void Prev_Click(object sender, RoutedEventArgs e) => _ = PlayNeighbourAsync(_prev);
    private void Next_Click(object sender, RoutedEventArgs e) => _ = PlayNeighbourAsync(_next);
    private void Back_Click(object sender, RoutedEventArgs e) => App.Window.ClosePlayer();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => App.Window.SetFullscreen(!App.Window.IsFullscreen);
    private void Stats_Click(object sender, RoutedEventArgs e) => _mpv?.Command("script-binding", "stats/display-stats-toggle");

    private void OnFullscreenChanged()
    {
        FullscreenIcon.Glyph = App.Window.IsFullscreen ? "" : "";
        var label = App.Window.IsFullscreen ? "Exit full screen" : "Full screen";
        ToolTipService.SetToolTip(FullscreenButton, label + " (F)");
        AutomationProperties.SetName(FullscreenButton, label);
        // The title bar (which can hold focus) appears or disappears with full screen: keep the keys on the player.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => EnsurePlayerFocus());
    }

    private void Video_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.PointerDeviceType == PointerDeviceType.Mouse) TogglePause();
        else { _lastPointerMove = DateTime.UtcNow; SetControlsVisible(true); }
    }

    private void Video_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Undo the single click's pause toggle (touch taps only show the controls, so there is nothing to undo).
        if (e.PointerDeviceType == PointerDeviceType.Mouse) TogglePause();
        App.Window.SetFullscreen(!App.Window.IsFullscreen);
    }

    private void Video_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(VideoPanel).Properties.MouseWheelDelta;
        ChangeVolume(delta > 0 ? 5 : -5);
    }

    private void ChangeVolume(double delta)
    {
        if (_mpv == null) return;
        // Read and write synchronously: the observed volume lags a little, and quick repeats (a held key, a fast
        // wheel) would otherwise all start from the same stale value.
        var v = Math.Clamp(Math.Round((_mpv.GetDouble("volume") ?? _mpv.Volume) + delta), 0, 150);
        _mpv.SetPropertySync("volume", v.ToString(CultureInfo.InvariantCulture));
        Toast($"Volume {v:0}%" + (_mpv.GetString("mute") == "yes" ? " (muted)" : ""));
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingVolume || _mpv == null) return;
        _mpv.SetProperty("volume", e.NewValue);
        // Dragging the volume up while muted means "I want to hear this".
        if (MuteToggle.IsChecked == true && e.NewValue > e.OldValue)
        {
            _mpv.SetProperty("mute", false);
            MuteToggle.IsChecked = false;
            UpdateMuteToggle();
        }
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        _mpv?.SetProperty("mute", MuteToggle.IsChecked == true);
        UpdateMuteToggle();
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _lastPointerMove = DateTime.UtcNow;
        SetControlsVisible(true);
    }

    private void Root_PointerExited(object sender, PointerRoutedEventArgs e) => PreviewBox.Visibility = Visibility.Collapsed;

    // =================================================================== track menus

    /// <summary>A player menu. When it was opened from the keyboard, focus goes back to its button on close.</summary>
    private MenuFlyout NewMenu(Control owner)
    {
        var menu = Popups.Themed(new MenuFlyout { Placement = FlyoutPlacementMode.Top });
        bool fromKeyboard = owner.FocusState == FocusState.Keyboard;
        menu.Opened += (_, _) => _flyoutsOpen++;
        menu.Closed += (_, _) =>
        {
            _flyoutsOpen = Math.Max(0, _flyoutsOpen - 1);
            if (fromKeyboard) owner.Focus(FocusState.Keyboard); else FocusPlayer();
        };
        return menu;
    }

    /// <summary>"English · Full dialogue", then the track's own title when it adds something (e.g. a release group).</summary>
    private static string SubtitleMenuText(MpvTrack t)
    {
        var purpose = t.IsSigns ? "Signs & songs" : t.IsCommentary ? "Commentary" : t.IsHearingImpaired ? "SDH" : "Full dialogue";
        var text = $"{Languages.DisplayName(t.Lang)} · {purpose}";
        var title = t.Title?.Trim();
        if (!string.IsNullOrEmpty(title) && !string.Equals(title, Languages.DisplayName(t.Lang), StringComparison.OrdinalIgnoreCase)
            && !System.Text.RegularExpressions.Regex.IsMatch(title, @".(?:srt|ass|ssa|vtt|sub|sup|idx)$|^[0-9a-f_-]{12,}", System.Text.RegularExpressions.RegexOptions.IgnoreCase) // file names / hashes
            && !System.Text.RegularExpressions.Regex.IsMatch(title, @"^(?:[\p{L} ]+?\s*[-–:,(\[]?\s*)?(?:full|dialog(?:ue)?s?|signs?|songs?|&|and|forced|sdh|cc|hi|subs?|subtitles?|[\s\-–:,()\[\]&/])+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            text += $"  ({title})";
        return text;
    }

    private static string TrackDetails(MpvTrack t)
    {
        var parts = new List<string>();
        if (t.Codec != null) parts.Add(MpvTrack.CodecName(t.Codec));
        if (t.Type == "audio" && t.Channels is int c) parts.Add(c switch { 1 => "Mono", 2 => "Stereo", 6 => "5.1", 8 => "7.1", _ => $"{c} ch" });
        if (t.External) parts.Add("External");
        return string.Join(" · ", parts);
    }

    private void AudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mpv == null) return;
        _tracks = MpvTrack.ParseList(_mpv.GetString("track-list"));
        var menu = NewMenu(AudioButton);
        foreach (var t in _tracks.Where(t => t.Type == "audio"))
        {
            // Technical details sit in the dimmed right-hand column so the language and name lead.
            var item = new RadioMenuFlyoutItem { Text = t.Label + (t.IsCommentary && t.Title == null ? " · Commentary" : ""), GroupName = "audio", IsChecked = t.Selected, KeyboardAcceleratorTextOverride = TrackDetails(t) };
            item.Click += (_, _) => SelectAudio(t);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No audio tracks", IsEnabled = false });
        menu.ShowAt(AudioButton);
    }

    private void SelectAudio(MpvTrack t)
    {
        _mpv?.SetProperty("aid", t.Id.ToString());
        Remember(m => { m.AudioLanguage = t.NormLang; m.AudioTitle = t.Title; });
        _ = ReportProgressAsync("AudioTrackChange");
    }

    private void SubsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mpv == null) return;
        _tracks = MpvTrack.ParseList(_mpv.GetString("track-list"));
        var subs = _tracks.Where(t => t.Type == "sub").ToList();
        var menu = NewMenu(SubsButton);
        // Section label: which choice the radio items below make (the secondary track is its own submenu).
        menu.Items.Add(new MenuFlyoutItem { Text = "Subtitle track", IsEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

        var off = new RadioMenuFlyoutItem { Text = "Off", GroupName = "sub", IsChecked = !subs.Any(s => s.Selected && s.Id.ToString() == _mpv.Sid) };
        off.Click += (_, _) => SelectSubtitle(null);
        menu.Items.Add(off);
        foreach (var t in subs)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = SubtitleMenuText(t),
                GroupName = "sub",
                IsChecked = t.Id.ToString() == _mpv.Sid,
                KeyboardAcceleratorTextOverride = TrackDetails(t),
            };
            item.Click += (_, _) => SelectSubtitle(t);
            menu.Items.Add(item);
        }

        if (subs.Count > 0)
        {
            var secondary = new MenuFlyoutSubItem { Text = "Secondary subtitle", Icon = new FontIcon { Glyph = "" } };
            var secOff = new RadioMenuFlyoutItem { Text = "Off", GroupName = "sub2", IsChecked = string.IsNullOrEmpty(_mpv.SecondarySid) || _mpv.SecondarySid == "no" };
            secOff.Click += (_, _) => _mpv?.SetProperty("secondary-sid", "no");
            secondary.Items.Add(secOff);
            foreach (var t in subs.Where(s => !s.IsBitmap))
            {
                var it = new RadioMenuFlyoutItem { Text = SubtitleMenuText(t), GroupName = "sub2", IsChecked = t.Id.ToString() == _mpv.SecondarySid };
                it.Click += (_, _) => _mpv?.SetProperty("secondary-sid", t.Id.ToString());
                secondary.Items.Add(it);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(secondary);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var options = new MenuFlyoutItem { Text = "Subtitle options…", Icon = new FontIcon { Glyph = "\uE8D2" } };
        ToolTipService.SetToolTip(options, "Timing, size, position and styling");
        bool menuFromKeyboard = SubsButton.FocusState == FocusState.Keyboard;
        options.Click += (_, _) => DispatcherQueue.TryEnqueue(() => ShowSubOptions(menuFromKeyboard));
        menu.Items.Add(options);
        var download = new MenuFlyoutItem { Text = "Download subtitles…", Icon = new FontIcon { Glyph = "" } };
        download.Click += async (_, _) => await OpenSubtitleSearchAsync();
        menu.Items.Add(download);
        menu.ShowAt(SubsButton);
    }

    private void SelectSubtitle(MpvTrack? t)
    {
        _userChangedSubs = true;
        _mpv?.SetProperty("sid", t != null ? t.Id.ToString() : "no");
        Remember(m =>
        {
            m.SubtitleLanguage = t?.NormLang ?? "off";
            m.SubtitleTitle = t?.Title;
            m.SubtitleSigns = t?.IsSigns ?? false;
        });
        _ = ReportProgressAsync("SubtitleTrackChange");
    }

    private void Remember(Action<SeriesTrackMemory> update)
    {
        if (!S.RememberSeriesTracks || _item?.SeriesId is not string sid) return;
        if (!S.SeriesTracks.TryGetValue(sid, out var m)) S.SeriesTracks[sid] = m = new SeriesTrackMemory();
        update(m);
        App.Settings.Save();
    }

    private async Task OpenSubtitleSearchAsync()
    {
        if (_item == null) return;
        bool wasPaused = _mpv?.Paused ?? true;
        _mpv?.SetProperty("pause", true);
        _flyoutsOpen++;
        try
        {
            var dialog = new SubtitleSearchDialog(_item, _source, _streamUrl) { XamlRoot = XamlRoot };
            await dialog.ShowAsync();
            if (dialog.Result != null)
            {
                _userChangedSubs = true;
                AddSubtitle(dialog.Result, select: true);
            }
        }
        finally
        {
            _flyoutsOpen = Math.Max(0, _flyoutsOpen - 1);
            if (!wasPaused) _mpv?.SetProperty("pause", false);
            FocusPlayer();
        }
    }

    private void SpeedButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = NewMenu(SpeedButton);
        foreach (var item in SpeedItems()) menu.Items.Add(item);
        menu.ShowAt(SpeedButton);
    }

    private IEnumerable<MenuFlyoutItemBase> SpeedItems()
    {
        foreach (var sp in new[] { 0.5, 0.75, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0 })
        {
            var item = new RadioMenuFlyoutItem { Text = sp == 1.0 ? "1× (normal)" : sp.ToString("0.##", CultureInfo.InvariantCulture) + "×", GroupName = "speed", IsChecked = Math.Abs((_mpv?.Speed ?? 1) - sp) < 0.01 };
            item.Click += (_, _) => _mpv?.SetProperty("speed", sp);
            yield return item;
        }
    }

    /// <summary>Developer hook for automated screenshots: opens one of the player menus.</summary>
    private async Task DevOpenMenuAsync(string which)
    {
        // Re-opens the menu if something dismissed it (screenshot tooling moves the window around), for 30 s.
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(i == 0 ? 1500 : 1000);
            if (_flyoutsOpen > 0) { if (i >= 1) App.DevReady("player-menu"); continue; }
            OpenDevMenu(which);
        }
    }

    private async Task DevSignalPlayingAsync()
    {
        // Give the first frames and the overlay a moment to render before screenshot tooling captures.
        await Task.Delay(2500);
        App.DevReady("player");
    }

    private void OpenDevMenu(string which)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                switch (which)
                {
                    case "audio": AudioButton_Click(AudioButton, new RoutedEventArgs()); break;
                    case "subs": SubsButton_Click(SubsButton, new RoutedEventArgs()); break;
                    case "speed": SpeedButton_Click(SpeedButton, new RoutedEventArgs()); break;
                    case "suboptions": ShowSubOptions(false); break;
                    case "volume": VolumeFlyout.ShowAt(VolumeButton); break;
                }
            }
            catch (Exception e) { Log.Warn("Dev menu failed: " + e); }
        });
    }

    // =================================================================== subtitle options flyout

    private bool _subOptionsInit;

    /// <summary>
    /// Opens subtitle options at the top right of the picture, where they don't cover the dialogue being tuned.
    /// </summary>
    private void ShowSubOptions(bool fromKeyboard)
    {
        _subOptionsFromKeyboard = fromKeyboard;
        double x = Math.Max(16, Overlay.ActualWidth - 24);
        SubOptionsFlyout.ShowAt(Overlay, new FlyoutShowOptions
        {
            Position = new Windows.Foundation.Point(x, 76),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            ShowMode = FlyoutShowMode.Standard,
        });
    }

    private void UpdateSubOptionHeaders()
    {
        // ValueChanged also fires while the page is still being built, before both sliders exist.
        if (SubScaleSlider == null || SubPosSlider == null) return;
        SubScaleSlider.Header = FormattableString.Invariant($"Size: {SubScaleSlider.Value:0.00}×");
        SubPosSlider.Header = $"Raise subtitles: {SubPosSlider.Value:0} %";
    }

    private void SubOptions_Opened(object sender, object e)
    {
        if (_mpv == null) return;
        _subOptionsInit = true;
        SubDelayText.Text = DelayLabel(_mpv.SubDelay);
        SubScaleSlider.Value = _mpv.GetDouble("sub-scale") ?? 1;
        SubPosSlider.Value = 100 - _userSubPos;
        var ov = _mpv.GetString("sub-ass-override") ?? "scale";
        AssOverrideBox.SelectedItem = AssOverrideBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == ov) ?? AssOverrideBox.Items[1];
        UpdateSubOptionHeaders();
        _subOptionsInit = false;
    }

    private static string DelayLabel(double v) => v == 0 ? "Timing: in sync with the file"
        : v < 0 ? FormattableString.Invariant($"Timing: {-v:0.0} s earlier") : FormattableString.Invariant($"Timing: {v:0.0} s later");

    private void SubDelay_Click(object sender, RoutedEventArgs e)
    {
        if (_mpv == null || sender is not Button { Tag: string tag }) return;
        double d = double.Parse(tag, CultureInfo.InvariantCulture);
        double v = d == 0 ? 0 : Math.Round(_mpv.SubDelay + d, 2);
        _mpv.SetProperty("sub-delay", v);
        SubDelayText.Text = DelayLabel(v);
    }

    private void SubScale_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateSubOptionHeaders();
        if (!_subOptionsInit) _mpv?.SetProperty("sub-scale", e.NewValue);
    }
    private void SubPos_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateSubOptionHeaders();
        if (_subOptionsInit) return;
        _userSubPos = 100 - Math.Round(e.NewValue);
        ApplySubPos();
    }

    private void AssOverride_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_subOptionsInit && AssOverrideBox.SelectedItem is ComboBoxItem { Tag: string v }) _mpv?.SetProperty("sub-ass-override", v);
    }

    // =================================================================== keyboard

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or PasswordBox) return;
        if (_mpv == null)
        {
            // The player couldn't start (error screen): Esc still leaves.
            if (e.Key == VirtualKey.Escape) { e.Handled = true; App.Window.ClosePlayer(); }
            return;
        }
        if (e.OriginalSource is Control c && !ReferenceEquals(c, this) && c.FocusState == FocusState.Keyboard
            && e.Key is VirtualKey.Space or VirtualKey.Enter or VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
                or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown)
        {
            _lastPointerMove = DateTime.UtcNow;
            return;
        }
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool handled = true;
        switch (e.Key)
        {
            case VirtualKey.Space or VirtualKey.K or VirtualKey.GamepadA: TogglePause(); break;
            case VirtualKey.Left: if (ctrl) _mpv.Command("add", "chapter", "-1"); else SeekRelative(shift ? -1 : -5); break;
            case VirtualKey.Right: if (ctrl) _mpv.Command("add", "chapter", "1"); else SeekRelative(shift ? 1 : 5); break;
            case VirtualKey.J: SeekRelative(-S.SeekStepSeconds); break;
            case VirtualKey.L: SeekRelative(S.SeekStepSeconds); break;
            case VirtualKey.Up: ChangeVolume(5); break;
            case VirtualKey.Down: ChangeVolume(-5); break;
            case VirtualKey.M: _mpv.Command("cycle", "mute"); Toast(_mpv.Muted ? "Unmuted" : "Muted"); break;
            case VirtualKey.F or VirtualKey.F11: App.Window.SetFullscreen(!App.Window.IsFullscreen); break;
            case VirtualKey.Enter when InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down):
                App.Window.SetFullscreen(!App.Window.IsFullscreen); break;
            case VirtualKey.Escape:
                if (App.Window.IsFullscreen) App.Window.SetFullscreen(false); else App.Window.ClosePlayer();
                break;
            case VirtualKey.N when shift || !ctrl: _ = PlayNeighbourAsync(_next); break;
            case VirtualKey.P: _ = PlayNeighbourAsync(_prev); break;
            case VirtualKey.S when ctrl: _mpv.Command("screenshot", "subtitles"); Toast("Screenshot saved to Pictures\\Winfin"); break;
            case VirtualKey.S: CycleSubtitle(); break;
            case VirtualKey.A: CycleAudio(); break;
            case VirtualKey.V: _mpv.Command("cycle", "sub-visibility"); break;
            case VirtualKey.Z: AdjustSubDelay(-0.1); break;
            case VirtualKey.X: AdjustSubDelay(0.1); break;
            case (VirtualKey)219: AdjustSpeed(-0.1); break; // [
            case (VirtualKey)221: AdjustSpeed(0.1); break;  // ]
            case VirtualKey.Back: _mpv.SetProperty("speed", 1.0); Toast("Speed 1×"); break;
            case VirtualKey.I: Stats_Click(this, new RoutedEventArgs()); break;
            case (VirtualKey)190: _mpv.Command("frame-step"); break;      // .
            case (VirtualKey)188: _mpv.Command("frame-back-step"); break; // ,
            case VirtualKey.Home: SeekTo(0); break;
            default:
                if (e.Key >= VirtualKey.Number0 && e.Key <= VirtualKey.Number9 && _mpv.Duration > 0)
                    SeekTo(_mpv.Duration * ((int)e.Key - (int)VirtualKey.Number0) / 10.0);
                else handled = false;
                break;
        }
        if (handled)
        {
            e.Handled = true;
            if (e.Key is not (VirtualKey.Space or VirtualKey.K)) { _lastPointerMove = DateTime.UtcNow; SetControlsVisible(true); }
        }
    }

    private void CycleSubtitle()
    {
        if (_mpv == null) return;
        var subs = _tracks.Where(t => t.Type == "sub").ToList();
        if (subs.Count == 0) { Toast("No subtitles"); return; }
        int cur = subs.FindIndex(t => t.Id.ToString() == _mpv.Sid);
        var next = cur + 1 < subs.Count ? subs[cur + 1] : null;
        SelectSubtitle(next);
        Toast(next == null ? "Subtitles off" : "Subtitles: " + next.Label);
    }

    private void CycleAudio()
    {
        if (_mpv == null) return;
        var audio = _tracks.Where(t => t.Type == "audio").ToList();
        if (audio.Count < 2) return;
        int cur = audio.FindIndex(t => t.Id.ToString() == _mpv.Aid);
        var next = audio[(cur + 1) % audio.Count];
        SelectAudio(next);
        Toast("Audio: " + next.Label);
    }

    private void AdjustSubDelay(double d)
    {
        if (_mpv == null) return;
        double v = Math.Round(_mpv.SubDelay + d, 2);
        _mpv.SetProperty("sub-delay", v);
        Toast($"Subtitle delay {v * 1000:+0;-0;0} ms");
    }

    private void AdjustSpeed(double d)
    {
        if (_mpv == null) return;
        double v = Math.Clamp(Math.Round(_mpv.Speed + d, 2), 0.25, 4);
        _mpv.SetProperty("speed", v);
        Toast($"Speed {v:0.##}×");
    }

    // =================================================================== misc UI

    private async void Toast(string text)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        ToastText.Text = text;
        ToastBorder.Visibility = Visibility.Visible;
        try { await Task.Delay(2200, cts.Token); ToastBorder.Visibility = Visibility.Collapsed; }
        catch (TaskCanceledException) { }
    }


    private void ShowError(string title, string message, bool canRetry)
    {
        _loading = false;
        BufferingRing.IsActive = false;
        ErrorTitle.Text = title;
        ErrorText.Text = message;
        ErrorRetry.Visibility = canRetry && _retryItem != null ? Visibility.Visible : Visibility.Collapsed;
        if (ErrorRetry.Visibility == Visibility.Visible) ErrorRetry.Focus(FocusState.Programmatic);
        ErrorPanel.Visibility = Visibility.Visible;
        SetControlsVisible(true);
    }

    /// <summary>Starts the same item again from the last position that was playing.</summary>
    private async void ErrorRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_retryItem == null) return;
        ErrorPanel.Visibility = Visibility.Collapsed;
        BufferingRing.IsActive = true;
        long? start = _lastKnownPos > 1 ? (long)(_lastKnownPos * TicksPerSecond) : null;
        await StartItemAsync(_retryItem, start, _source?.Id);
        FocusPlayer();
    }

    private static int GetRefreshRate()
    {
        var hdc = GetDC(0);
        try { return GetDeviceCaps(hdc, 116 /* VREFRESH */); }
        finally { ReleaseDC(0, hdc); }
    }

    private static readonly Lazy<InputCursor?> BlankCursor = new(CreateBlankCursor);
    private static nint _blankHCursor;
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);

    /// <summary>A 32x32 cursor with every pixel transparent, wrapped through IInputCursorStaticsInterop.CreateFromHCursor.</summary>
    private static unsafe InputCursor? CreateBlankCursor()
    {
        try
        {
            var andMask = new byte[128]; Array.Fill(andMask, (byte)0xFF); // AND 1 + XOR 0 = transparent
            var xorMask = new byte[128];
            nint hcursor;
            fixed (byte* a = andMask, x = xorMask) hcursor = CreateCursor(GetModuleHandleW(0), 0, 0, 32, 32, a, x);
            if (hcursor == 0) return null;
            _blankHCursor = hcursor;
            var factory = WinRT.ActivationFactory.Get("Microsoft.UI.Input.InputCursor", new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117"));
            nint thisPtr = factory.ThisPtr, result = 0;
            var vtbl = *(nint**)thisPtr;
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)vtbl[6])(thisPtr, hcursor, &result); // CreateFromHCursor
            if (hr < 0 || result == 0) return null;
            try { return InputCursor.FromAbi(result); }
            finally { Marshal.Release(result); }
        }
        catch (Exception e) { Log.Warn("Blank cursor unavailable: " + e.Message); return null; }
    }

    [DllImport("user32.dll")] private static extern unsafe nint CreateCursor(nint instance, int hotX, int hotY, int width, int height, byte* andPlane, byte* xorPlane);
    [DllImport("kernel32.dll")] private static extern nint GetModuleHandleW(nint name);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint hdc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint hdc, int index);
}
