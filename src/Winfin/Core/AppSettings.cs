using System.Text.Json;
using System.Text.Json.Serialization;

namespace Winfin.Core;

public enum SubtitleMode
{
    /// <summary>Show subtitles when the audio isn't in one of your subtitle languages; otherwise only signs/forced.</summary>
    Smart,
    /// <summary>Always show subtitles in your preferred language.</summary>
    Always,
    /// <summary>Only forced / signs &amp; songs tracks.</summary>
    OnlyForced,
    /// <summary>Follow the file's default flags.</summary>
    FileDefault,
    /// <summary>Never show subtitles automatically.</summary>
    Off,
}

public enum QualityProfile { Fast, Balanced, HighQuality }
public enum AppTheme { System, Light, Dark }
public enum AssOverride { Keep, Scale, Force }

/// <summary>What happens when playback reaches an intro, recap, credits, preview or ad.</summary>
public enum SkipMode
{
    /// <summary>Nothing automatic (the skip button still shows if enabled).</summary>
    Off,
    /// <summary>Skip right away.</summary>
    On,
    /// <summary>Count down first (<see cref="AppSettings.SkipDelaySeconds"/>); the skip can be cancelled meanwhile.</summary>
    Delayed,
}

public sealed class SeriesTrackMemory
{
    public string? AudioLanguage { get; set; }
    public string? AudioTitle { get; set; }
    /// <summary>"off" when the user turned subtitles off for this series.</summary>
    public string? SubtitleLanguage { get; set; }
    public string? SubtitleTitle { get; set; }
    public bool SubtitleSigns { get; set; }
}

public sealed class AppSettings
{
    // ---- account ----
    public string? ServerUrl { get; set; }
    public string? ServerId { get; set; }
    public string? ServerName { get; set; }
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");

    // ---- appearance ----
    public AppTheme Theme { get; set; } = AppTheme.System;

    // ---- languages ----
    public List<string> AudioLanguages { get; set; } = ["jpn", "eng"];
    public List<string> SubtitleLanguages { get; set; } = ["eng"];
    public SubtitleMode SubtitleMode { get; set; } = SubtitleMode.Smart;
    public bool PreferFullSubtitles { get; set; } = true;
    public bool PreferStyledSubtitles { get; set; } = true;
    public bool AvoidHearingImpaired { get; set; } = true;
    public bool RememberSeriesTracks { get; set; } = true;
    public Dictionary<string, SeriesTrackMemory> SeriesTracks { get; set; } = new();

    // ---- subtitle appearance (applies to plain text subs, and ASS when overridden) ----
    public AssOverride AssOverride { get; set; } = AssOverride.Scale;
    public double SubtitleScale { get; set; } = 1.0;
    public string SubtitleFont { get; set; } = "Segoe UI Semibold";
    public int SubtitleFontSize { get; set; } = 44;
    public string SubtitleColor { get; set; } = "#FFFFFFFF";
    public string SubtitleBorderColor { get; set; } = "#FF000000";
    public double SubtitleBorderSize { get; set; } = 2.6;
    public double SubtitleShadowOffset { get; set; } = 1.0;
    public bool SubtitleBackgroundBox { get; set; }
    public int SubtitlePosition { get; set; } = 100;
    public bool SubtitleBlendWithVideo { get; set; }

    // ---- playback ----
    public string HardwareDecoding { get; set; } = "auto";
    public QualityProfile Quality { get; set; } = QualityProfile.HighQuality;
    public bool Deband { get; set; } = true;
    public bool SmoothMotion { get; set; }
    public int CacheMegabytes { get; set; } = 512;
    public int ReadaheadSeconds { get; set; } = 120;
    public double Volume { get; set; } = 100;
    public int SeekStepSeconds { get; set; } = 10;
    public bool AutoPlayNextEpisode { get; set; } = true;
    public int NextEpisodeCountdownSeconds { get; set; } = 10;
    public bool ShowSkipButtons { get; set; } = true;
    public SkipMode SkipIntro { get; set; }
    public SkipMode SkipCredits { get; set; }
    public SkipMode SkipRecap { get; set; }
    public SkipMode SkipPreview { get; set; }
    /// <summary>Ads (Jellyfin "Commercial" segments). Always skipped right away up to 0.1.22, so that stays the default.</summary>
    public SkipMode SkipAds { get; set; } = SkipMode.On;
    /// <summary>Countdown before a <see cref="SkipMode.Delayed"/> skip.</summary>
    public int SkipDelaySeconds { get; set; } = 5;
    // Up to 0.1.16 auto-skip was on/off: read once and turned into the modes above (see SettingsService.Migrate).
    public bool? AutoSkipIntro { get; set; }
    public bool? AutoSkipCredits { get; set; }
    public bool? AutoSkipRecap { get; set; }
    public bool? AutoSkipPreview { get; set; }
    public bool DetectSegmentsFromChapters { get; set; } = true;
    public bool StartFullscreen { get; set; }
    public string ExtraMpvOptions { get; set; } = "";

    // ---- subtitle downloads ----
    public bool AutoDownloadSubtitles { get; set; } = true;
    public bool UploadDownloadedSubtitles { get; set; } = true;
    public bool JellyfinProviderEnabled { get; set; } = true;
    public bool JimakuEnabled { get; set; }
    public bool JimakuAnimeOnly { get; set; } = true;
    public bool OpenSubtitlesEnabled { get; set; }
    public string? OpenSubtitlesUsername { get; set; }
    public bool SubDlEnabled { get; set; }
    public List<string> ProviderOrder { get; set; } = ["jellyfin", "jimaku", "opensubtitles", "subdl"];

    // ---- updates ----
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Schema version for one-off migrations.</summary>
    public int SettingsVersion { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext;

public sealed class SettingsService
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private Timer? _saveTimer;

    public AppSettings Current { get; private set; } = new();
    public event Action? Changed;

    // Let background smoke tests start with an empty profile without touching the installed user's settings.
    public static string DataDirectory { get; } = Environment.GetEnvironmentVariable("WINFIN_DEV_BACKGROUND") == "1"
        && Environment.GetEnvironmentVariable("WINFIN_DEV_DATA") is { Length: > 0 } path
        ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Winfin");

    // MSIX redirected LocalAppData writes into the package's private directory. Import before
    // the old app is uninstalled. Passwords and tokens stay in Windows Credential Locker.
    internal static void ImportMsixSettings()
    {
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages", "McQuenji.Winfin_bjd6j4svdwxxm", "LocalCache", "Local", "Winfin", "settings.json");
        var target = Path.Combine(DataDirectory, "settings.json");
        try
        {
            if (!File.Exists(source) || File.GetLastWriteTimeUtc(source) <= File.GetLastWriteTimeUtc(target)) return;
            var json = File.ReadAllText(source);
            if (JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings) == null) return;
            Directory.CreateDirectory(DataDirectory);
            var temp = target + ".import";
            File.WriteAllText(temp, json);
            if (File.Exists(target)) File.Replace(temp, target, target + ".before-msix-import");
            else File.Move(temp, target);
        }
        catch (Exception e) { Log.Warn("Could not import MSIX settings: " + e.Message); }
    }

    public SettingsService()
    {
        Directory.CreateDirectory(DataDirectory);
        _path = Path.Combine(DataDirectory, "settings.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_path))
                Current = JsonSerializer.Deserialize(File.ReadAllText(_path), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch
        {
            try { File.Copy(_path, _path + ".broken", true); } catch { }
            Current = new AppSettings();
        }
        Current.SeriesTracks ??= new();
        Migrate();
    }

    private const int CurrentVersion = 3;

    private void Migrate()
    {
        var s = Current;
        if (s.SettingsVersion < 2)
        {
            // Up to 0.1.7, merely opening Settings saved the sliders' minimum values (scale 0.5, position 50),
            // which made subtitles small and vertically centred. Restore the defaults for those exact values.
            if (Math.Abs(s.SubtitleScale - 0.5) < 0.001) s.SubtitleScale = 1.0;
            if (s.SubtitlePosition <= 50) s.SubtitlePosition = 100;
        }
        if (s.SettingsVersion < 3)
        {
            static SkipMode From(bool? on) => on == true ? SkipMode.On : SkipMode.Off;
            s.SkipIntro = From(s.AutoSkipIntro);
            s.SkipCredits = From(s.AutoSkipCredits);
            s.SkipRecap = From(s.AutoSkipRecap);
            s.SkipPreview = From(s.AutoSkipPreview);
        }
        s.AutoSkipIntro = s.AutoSkipCredits = s.AutoSkipRecap = s.AutoSkipPreview = null;
        s.SkipDelaySeconds = Math.Clamp(s.SkipDelaySeconds, 1, 30);
        s.SubtitlePosition = Math.Clamp(s.SubtitlePosition, 50, 100);
        s.SettingsVersion = CurrentVersion;
    }

    /// <summary>Debounced save; call after mutating <see cref="Current"/>.</summary>
    public void Save()
    {
        lock (_lock)
        {
            _saveTimer?.Dispose();
            _saveTimer = new Timer(_ => SaveNow(), null, 400, Timeout.Infinite);
        }
        Changed?.Invoke();
    }

    public void SaveNow()
    {
        lock (_lock)
        {
            try
            {
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, SettingsJsonContext.Default.AppSettings));
                File.Move(tmp, _path, true);
            }
            catch { }
        }
    }
}
