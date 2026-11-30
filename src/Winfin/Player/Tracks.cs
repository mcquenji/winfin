using System.Text.Json;
using System.Text.RegularExpressions;
using Winfin.Core;

namespace Winfin.Player;

public sealed class MpvTrack
{
    public long Id { get; init; }
    public string Type { get; init; } = "";       // video, audio, sub
    public string? Lang { get; init; }
    public string? Title { get; init; }
    public string? Codec { get; init; }
    public bool Default { get; init; }
    public bool Forced { get; init; }
    public bool External { get; init; }
    public bool HearingImpaired { get; init; }
    public bool Selected { get; init; }
    public bool Image { get; init; }
    public bool AlbumArt { get; init; }
    public int? FfIndex { get; init; }
    public int? Channels { get; init; }
    public string? ExternalFilename { get; init; }

    public string NormLang => Languages.Normalize(Lang);

    private static readonly Regex SignsRegex = new(@"\b(signs?|songs?|s\s*&\s*s|forced|titles?\s*only|karaoke|op\s*/\s*ed)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HiRegex = new(@"\b(sdh|cc|hi|hearing[\s-]?impaired)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CommentaryRegex = new(@"commentary|kommentar|description|audio\s*desc", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Signs &amp; songs / forced track (only translates on-screen text and lyrics).</summary>
    public bool IsSigns => Forced || LooksLikeSigns(Title);

    /// <summary>A track title like "Signs &amp; Songs" or "Forced".</summary>
    public static bool LooksLikeSigns(string? title) => title != null && SignsRegex.IsMatch(title);
    public bool IsHearingImpaired => HearingImpaired || (Title != null && HiRegex.IsMatch(Title));
    public bool IsCommentary => Title != null && CommentaryRegex.IsMatch(Title);
    public bool IsStyled => Codec is "ass" or "ssa";
    public bool IsBitmap => Image || Codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "pgs" or "vobsub";

    public string Label
    {
        get
        {
            var parts = new List<string>();
            parts.Add(Languages.DisplayName(Lang));
            if (!string.IsNullOrWhiteSpace(Title) && !string.Equals(Title, Languages.DisplayName(Lang), StringComparison.OrdinalIgnoreCase)) parts.Add(Title!);
            return string.Join(" – ", parts);
        }
    }

    public string Details
    {
        get
        {
            var parts = new List<string>();
            if (Codec != null) parts.Add(CodecName(Codec));
            if (Channels is int c) parts.Add(c switch { 1 => "Mono", 2 => "Stereo", 6 => "5.1", 8 => "7.1", _ => $"{c} ch" });
            if (Forced) parts.Add("Forced");
            if (Default) parts.Add("Default");
            if (IsHearingImpaired) parts.Add("SDH");
            if (External) parts.Add("External");
            return string.Join(" · ", parts);
        }
    }

    public static string CodecName(string codec) => codec switch
    {
        "ass" => "ASS", "ssa" => "SSA", "subrip" => "SRT", "webvtt" => "WebVTT", "mov_text" => "MP4 Text",
        "hdmv_pgs_subtitle" => "PGS", "dvd_subtitle" => "VobSub", "dvb_subtitle" => "DVB",
        "aac" => "AAC", "ac3" => "Dolby Digital", "eac3" => "Dolby Digital+", "truehd" => "TrueHD", "dts" => "DTS",
        "flac" => "FLAC", "opus" => "Opus", "vorbis" => "Vorbis", "mp3" => "MP3", "pcm_s16le" or "pcm_s24le" => "PCM",
        _ => codec.ToUpperInvariant(),
    };

    public static List<MpvTrack> ParseList(string? json)
    {
        var list = new List<MpvTrack>();
        if (string.IsNullOrEmpty(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                list.Add(new MpvTrack
                {
                    Id = e.TryGetProperty("id", out var id) ? id.GetInt64() : 0,
                    Type = Str(e, "type") ?? "",
                    Lang = Str(e, "lang"),
                    Title = Str(e, "title"),
                    Codec = Str(e, "codec"),
                    Default = Bool(e, "default"),
                    Forced = Bool(e, "forced"),
                    External = Bool(e, "external"),
                    HearingImpaired = Bool(e, "hearing-impaired"),
                    Selected = Bool(e, "selected"),
                    Image = Bool(e, "image"),
                    AlbumArt = Bool(e, "albumart"),
                    FfIndex = e.TryGetProperty("ff-index", out var ff) && ff.ValueKind == JsonValueKind.Number ? ff.GetInt32() : null,
                    Channels = e.TryGetProperty("demux-channel-count", out var ch) && ch.ValueKind == JsonValueKind.Number ? ch.GetInt32() : null,
                    ExternalFilename = Str(e, "external-filename"),
                });
            }
        }
        catch { }
        return list;
    }

    private static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
}

public sealed class Chapter
{
    public double Time { get; init; }
    public string? Title { get; init; }

    public static List<Chapter> ParseList(string? json)
    {
        var list = new List<Chapter>();
        if (string.IsNullOrEmpty(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.EnumerateArray())
                list.Add(new Chapter
                {
                    Time = e.TryGetProperty("time", out var t) ? t.GetDouble() : 0,
                    Title = e.TryGetProperty("title", out var ti) ? ti.GetString() : null,
                });
        }
        catch { }
        return list;
    }
}

/// <summary>
/// Picks audio/subtitle tracks from the user's ordered language preferences.
/// Tuned for anime: prefers full dialogue subs over signs &amp; songs, styled ASS over SRT,
/// and avoids SDH/commentary unless nothing else matches.
/// </summary>
public static class TrackSelector
{
    public static MpvTrack? PickAudio(IReadOnlyList<MpvTrack> tracks, AppSettings s, SeriesTrackMemory? memory)
    {
        var audio = tracks.Where(t => t.Type == "audio").ToList();
        if (audio.Count == 0) return null;

        // Remembered choice for this series wins (exact title first, then language).
        if (memory?.AudioLanguage is string ml)
        {
            var byLang = audio.Where(t => t.NormLang == Languages.Normalize(ml)).ToList();
            var exact = byLang.FirstOrDefault(t => memory.AudioTitle != null && string.Equals(t.Title, memory.AudioTitle, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            if (byLang.Count > 0) return BestAudio(byLang);
        }

        foreach (var pref in s.AudioLanguages)
        {
            var matches = audio.Where(t => t.NormLang == Languages.Normalize(pref)).ToList();
            if (matches.Count > 0) return BestAudio(matches);
        }
        return audio.FirstOrDefault(t => t.Default && !t.IsCommentary) ?? audio.FirstOrDefault(t => !t.IsCommentary) ?? audio[0];
    }

    private static MpvTrack BestAudio(List<MpvTrack> candidates)
        => candidates.OrderBy(t => t.IsCommentary ? 1 : 0).ThenBy(t => t.Default ? 0 : 1).ThenByDescending(t => t.Channels ?? 0).First();

    /// <summary>Returns the subtitle track to show, or null for "off".</summary>
    public static MpvTrack? PickSubtitle(IReadOnlyList<MpvTrack> tracks, MpvTrack? audio, AppSettings s, SeriesTrackMemory? memory)
    {
        var subs = tracks.Where(t => t.Type == "sub").ToList();
        if (subs.Count == 0) return null;

        if (memory?.SubtitleLanguage is string ml)
        {
            if (ml == "off") return null;
            var byLang = subs.Where(t => t.NormLang == Languages.Normalize(ml)).ToList();
            var exact = byLang.FirstOrDefault(t => memory.SubtitleTitle != null && string.Equals(t.Title, memory.SubtitleTitle, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var sameKind = byLang.Where(t => t.IsSigns == memory.SubtitleSigns).ToList();
            if (sameKind.Count > 0) return Rank(sameKind, s, wantFull: !memory.SubtitleSigns).First();
            if (byLang.Count > 0) return Rank(byLang, s, wantFull: !memory.SubtitleSigns).First();
        }

        string audioLang = audio?.NormLang ?? "und";
        var prefs = s.SubtitleLanguages.Select(Languages.Normalize).ToList();

        switch (s.SubtitleMode)
        {
            case SubtitleMode.Off:
                return null;

            case SubtitleMode.FileDefault:
                return subs.FirstOrDefault(t => t.Default) ?? subs.FirstOrDefault(t => t.Forced);

            case SubtitleMode.OnlyForced:
                return ForcedFor(subs, audioLang, prefs, s);

            case SubtitleMode.Always:
                return FullByPreference(subs, prefs, s) ?? subs.FirstOrDefault(t => t.Default);

            case SubtitleMode.Smart:
            default:
                // Audio in a language the user reads subtitles in => they understand it: only signs/forced.
                bool understood = audioLang != "und" && prefs.Contains(audioLang);
                if (understood) return ForcedFor(subs, audioLang, prefs, s);
                return FullByPreference(subs, prefs, s);
        }
    }

    private static MpvTrack? FullByPreference(List<MpvTrack> subs, List<string> prefs, AppSettings s)
    {
        foreach (var lang in prefs)
        {
            var matches = subs.Where(t => t.NormLang == lang).ToList();
            if (matches.Count == 0) continue;
            return Rank(matches, s, wantFull: s.PreferFullSubtitles).First();
        }
        return null;
    }

    private static MpvTrack? ForcedFor(List<MpvTrack> subs, string audioLang, List<string> prefs, AppSettings s)
    {
        // Forced track in the audio language, else signs track in the first preferred language.
        var forced = subs.Where(t => t.IsSigns && t.NormLang == audioLang).ToList();
        if (forced.Count > 0) return Rank(forced, s, wantFull: false).First();
        foreach (var lang in prefs)
        {
            var signs = subs.Where(t => t.IsSigns && t.NormLang == lang).ToList();
            if (signs.Count > 0) return Rank(signs, s, wantFull: false).First();
        }
        return null;
    }

    private static IEnumerable<MpvTrack> Rank(List<MpvTrack> candidates, AppSettings s, bool wantFull)
        => candidates
            .OrderBy(t => wantFull ? (t.IsSigns ? 1 : 0) : (t.IsSigns ? 0 : 1))
            .ThenBy(t => s.AvoidHearingImpaired && t.IsHearingImpaired ? 1 : 0)
            .ThenBy(t => s.PreferStyledSubtitles ? (t.IsStyled ? 0 : t.IsBitmap ? 2 : 1) : 0)
            .ThenBy(t => t.Default ? 0 : 1)
            .ThenBy(t => t.Id);

    /// <summary>
    /// Subtitle languages worth downloading, best first: every preferred language ranked above the best one the file
    /// already has full subtitles for. Empty when nothing should be downloaded (subtitles not wanted, or the top
    /// preference is already present).
    /// </summary>
    public static List<string> LanguagesToDownload(IReadOnlyList<MpvTrack> tracks, MpvTrack? audio, AppSettings s)
    {
        if (s.SubtitleMode is SubtitleMode.Off or SubtitleMode.OnlyForced or SubtitleMode.FileDefault) return [];
        var prefs = s.SubtitleLanguages.Select(Languages.Normalize).Distinct().ToList();
        string audioLang = audio?.NormLang ?? "und";
        if (s.SubtitleMode == SubtitleMode.Smart && prefs.Contains(audioLang)) return [];
        var fullSubs = tracks.Where(t => t.Type == "sub" && !t.IsSigns).Select(t => t.NormLang).ToHashSet();
        return prefs.TakeWhile(l => !fullSubs.Contains(l)).ToList();
    }
}
