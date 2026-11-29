using System.Text.RegularExpressions;
using Winfin.Jellyfin;

namespace Winfin.Subtitles;

/// <summary>Everything a provider may use to find subtitles for an item.</summary>
public sealed class SubtitleSearchContext
{
    public required BaseItemDto Item { get; init; }
    public BaseItemDto? Series { get; init; }
    public MediaSourceInfo? Source { get; init; }
    public string? StreamUrl { get; init; }
    public string? FileName => Source?.Path is string p ? Path.GetFileNameWithoutExtension(p.Replace('\\', '/').Split('/').Last()) : Item.Name;
    public bool IsAnime { get; init; }
    public string? MovieHash { get; set; }

    public bool IsEpisode => Item.IsEpisode;
    public string Title => IsEpisode ? (Item.SeriesName ?? Series?.Name ?? Item.Name ?? "") : (Item.Name ?? "");
    public int? Season => Item.ParentIndexNumber;
    public int? Episode => Item.IndexNumber;
    public int? Year => IsEpisode ? Series?.ProductionYear ?? Item.ProductionYear : Item.ProductionYear;

    public string? Imdb => Item.ProviderId("Imdb");
    public string? Tmdb => Item.ProviderId("Tmdb");
    public string? SeriesImdb => (Series ?? Item).ProviderId("Imdb") is string s && IsEpisode && Series != null ? s : null;
    public string? SeriesTmdb => IsEpisode ? Series?.ProviderId("Tmdb") : null;
    public string? AniList => Item.ProviderId("AniList") ?? Series?.ProviderId("AniList");
}

public sealed class SubtitleCandidate
{
    public required string ProviderId { get; init; }
    public required string ProviderName { get; init; }
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Language { get; init; } = "und";     // ISO 639-2
    public string? Format { get; init; }
    public int? Downloads { get; init; }
    public double? Rating { get; init; }
    public bool HashMatch { get; init; }
    public bool HearingImpaired { get; init; }
    public bool Forced { get; init; }
    public bool MachineTranslated { get; init; }
    public string? Author { get; init; }
    public string? Comment { get; init; }
    public object? Tag { get; init; }
    public double Score { get; set; }

    public string LanguageName => Core.Languages.DisplayName(Language);
    public string Info
    {
        get
        {
            var p = new List<string> { ProviderName, LanguageName };
            if (Format != null) p.Add(Format.ToUpperInvariant());
            if (Downloads is int d) p.Add($"{d:N0} downloads");
            if (HashMatch) p.Add("Exact file match");
            if (HearingImpaired) p.Add("SDH");
            if (Forced) p.Add("Forced");
            if (MachineTranslated) p.Add("Machine translated");
            if (Author != null) p.Add("by " + Author);
            return string.Join(" · ", p);
        }
    }
}

public sealed class DownloadedSubtitle
{
    public required byte[] Data { get; init; }
    public required string Format { get; init; }   // ass, srt, vtt ...
    public required string Language { get; init; } // ISO 639-2
    public string FileName { get; init; } = "subtitle";
    public bool Forced { get; init; }
    public bool HearingImpaired { get; init; }
}

public interface ISubtitleProvider
{
    string Id { get; }
    string Name { get; }
    bool IsEnabled { get; }
    /// <summary>True if the provider stores the result in Jellyfin by itself (no upload needed).</summary>
    bool AttachesOnServer { get; }
    Task<List<SubtitleCandidate>> SearchAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct);
    /// <summary>Downloads the subtitle. Returns null when the server attached it directly.</summary>
    Task<DownloadedSubtitle?> DownloadAsync(SubtitleCandidate candidate, SubtitleSearchContext ctx, CancellationToken ct);
}

public static partial class SubtitleText
{
    public static readonly string[] SubtitleExtensions = [".ass", ".ssa", ".srt", ".vtt", ".sub", ".sup", ".smi"];

    public static bool IsSubtitleFile(string name) => SubtitleExtensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    public static string FormatOf(string name) => Path.GetExtension(name).TrimStart('.').ToLowerInvariant() switch
    {
        "ssa" => "ssa", "ass" => "ass", "vtt" => "vtt", "sub" => "sub", "sup" => "sup", "smi" => "smi", _ => "srt",
    };

    [GeneratedRegex(@"(?:^|[^a-z0-9])(?:s\d{1,2}[ ._-]?e|ep?\.?\s?|episode\s?|第|#|\s-\s|\[|_)0*(\d{1,4})(?:v\d)?(?:話|[^0-9]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeRegex();

    /// <summary>Episode numbers that appear in a release file name (best effort).</summary>
    public static HashSet<int> EpisodeNumbers(string name)
    {
        var set = new HashSet<int>();
        var n = Path.GetFileNameWithoutExtension(name);
        // Drop resolution / codec / CRC noise that looks numeric.
        n = Regex.Replace(n, @"\b(\d{3,4}p|[xh]\.?26[45]|10bit|8bit|[0-9A-F]{8}|(19|20)\d{2})\b", " ", RegexOptions.IgnoreCase);
        foreach (Match m in EpisodeRegex().Matches(n))
            if (int.TryParse(m.Groups[1].Value, out var e)) set.Add(e);
        return set;
    }

    /// <summary>0..1 similarity of release names (token overlap).</summary>
    public static double NameSimilarity(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
        static HashSet<string> Tokens(string s) => Regex.Split(s.ToLowerInvariant(), @"[^a-z0-9]+").Where(t => t.Length > 1).ToHashSet();
        var ta = Tokens(a); var tb = Tokens(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        return (double)ta.Intersect(tb).Count() / Math.Max(ta.Count, tb.Count);
    }

    public static string DetectLanguageFromName(string name, string fallback)
    {
        var n = name.ToLowerInvariant();
        if (Regex.IsMatch(n, @"[\.\[\(_ -](en|eng|english)[\.\]\)_ -]")) return "eng";
        if (Regex.IsMatch(n, @"[\.\[\(_ -](ja|jp|jpn|japanese)[\.\]\)_ -]")) return "jpn";
        if (Regex.IsMatch(n, @"[\.\[\(_ -](zh|chs|cht|chi|chinese|sc|tc)[\.\]\)_ -]")) return "chi";
        return fallback;
    }
}
