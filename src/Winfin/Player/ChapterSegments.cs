using System.Globalization;
using System.Text.RegularExpressions;
using Winfin.Jellyfin;

namespace Winfin.Player;

/// <summary>A subtitle line's time span, in seconds.</summary>
public readonly record struct Cue(double Start, double End);

/// <summary>
/// Finds intro / credits / preview / recap sections when the server has no media segments.
/// <list type="number">
/// <item>Chapter names ("OP", "Opening", "ED", "Ending", "Credits", "Preview", "Recap", ...).</item>
/// <item>Unnamed chapters ("Chapter 1..7"): anime openings and endings are almost always 80–100 s long. The intro is
/// such a chapter near the start, the credits one near the end, and a short final chapter after the credits is the
/// next-episode preview.</item>
/// <item>When a text subtitle with dialogue is available locally, chapters full of dialogue are rejected and
/// dialogue-free chapters of a plausible length are accepted (songs are usually only in Signs &amp; Songs tracks).</item>
/// <item>Files without usable chapters: a song-length stretch without dialogue near the start is the opening, and one
/// near the end the credits (<see cref="DetectFromDialogue"/>).</item>
/// </list>
/// </summary>
public static partial class ChapterSegments
{
    private const long Tps = 10_000_000;

    // Strong names say "opening/ending song". Many releases also call the cold open "Intro"/"Introduction" and the
    // scene after the credits "Outro": those names only count when nothing stronger exists and the length fits a song.
    [GeneratedRegex(@"^\s*(op|opening|oped)(\s*(\d+|theme|song|credits))?\s*$|\bopening\b|オープニング|опенинг", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningName();
    [GeneratedRegex(@"^\s*intro(duction)?(\s*\d+)?\s*$|\bintro\b", RegexOptions.IgnoreCase)]
    private static partial Regex WeakIntroName();
    [GeneratedRegex(@"^\s*(ed|ending|credits|end\s*credits)(\s*(\d+|theme|song|credits))?\s*$|\b(ending|credits)\b|エンディング|эндинг", RegexOptions.IgnoreCase)]
    private static partial Regex EndingName();
    [GeneratedRegex(@"^\s*outro\s*$|\boutro\b", RegexOptions.IgnoreCase)]
    private static partial Regex WeakOutroName();
    [GeneratedRegex(@"preview|next\s*(episode|time)|yokoku|予告", RegexOptions.IgnoreCase)]
    private static partial Regex PreviewName();
    [GeneratedRegex(@"recap|previously|summary|zusammenfassung", RegexOptions.IgnoreCase)]
    private static partial Regex RecapName();

    private sealed record Part(int Index, double Start, double End, string? Title)
    {
        public double Length => End - Start;
        public bool Named(Regex r) => Title != null && r.IsMatch(Title);
    }

    /// <param name="dialogueLines">Number of dialogue lines between two times, or null when unknown.</param>
    public static List<MediaSegmentDto> Detect(IReadOnlyList<Chapter> chapters, double duration, Func<double, double, int>? dialogueLines = null)
    {
        var result = new List<MediaSegmentDto>();
        if (chapters.Count < 2 || duration < 600) return result;
        var ordered = chapters.OrderBy(c => c.Time).ToList();
        var parts = ordered
            .Select((c, i) => new Part(i, c.Time, i + 1 < ordered.Count ? ordered[i + 1].Time : duration, c.Title))
            .Where(p => p.Length > 1).ToList();
        if (parts.Count < 2) return result;

        bool LooksLikeSong(Part p, double min, double max)
        {
            if (dialogueLines != null)
            {
                int lines = dialogueLines(p.Start, p.End);
                if (lines > 3) return false;                        // people are talking: not an OP/ED
                return p.Length >= min - 20 && p.Length <= max + 35; // dialogue-free: allow a wider range
            }
            return p.Length >= min && p.Length <= max;
        }

        // Names alone aren't enough: an opening sits in the first half and credits in the second. Otherwise a chapter
        // like "Opening Credits" counts as the credits, or a stray "OP" at the end makes auto-skip jump to the end.
        double half = duration / 2;
        Part? intro = parts.FirstOrDefault(p => p.Named(OpeningName()) && p.Length < 240 && p.Start < half)
                      ?? parts.FirstOrDefault(p => p.Named(WeakIntroName()) && p.Start < half && LooksLikeSong(p, 60, 130));
        Part? outro = parts.LastOrDefault(p => p.Named(EndingName()) && p.Length < 300 && p.End > half && p != intro)
                      ?? parts.LastOrDefault(p => p.Named(WeakOutroName()) && p.End > half && p != intro && LooksLikeSong(p, 60, 150));
        Part? preview = parts.LastOrDefault(p => p.Named(PreviewName()) && p.Length < 120 && p.Start > half);
        Part? recap = parts.FirstOrDefault(p => p.Named(RecapName()) && p.Length < 300 && p.Start < half);

        // Unnamed (or generically named) chapters: lengths and positions. Needs a few chapters to mean anything.
        if (parts.Count >= 3)
        {
            double Closeness(Part p) => Math.Abs(p.Length - 90);
            intro ??= parts
                .Where(p => p.Start < Math.Min(duration * 0.4, 600) && p != outro && p != recap && LooksLikeSong(p, 70, 115))
                .OrderBy(Closeness).FirstOrDefault();
            // The credits: the chapter with the least dialogue, then not a final chapter that follows another
            // candidate (that's a scene after the credits), then the latest one.
            var outroCandidates = parts
                .Where(p => p.End >= duration * 0.6 && p != intro && p != preview && LooksLikeSong(p, 70, 135)).ToList();
            bool AfterCredits(Part p) => p == parts[^1] && parts.Count >= 2 && outroCandidates.Contains(parts[^2]);
            int Talk(Part p) => dialogueLines == null ? 0 : Math.Max(0, dialogueLines(p.Start, p.End) - 1); // 1 stray line at a boundary is fine
            outro ??= outroCandidates
                .OrderBy(Talk).ThenBy(p => AfterCredits(p) ? 1 : 0).ThenByDescending(p => p.Start).FirstOrDefault();
            if (preview == null && outro != null)
            {
                var last = parts[^1];
                if (last != outro && last.Start >= outro.End - 1 && last.Length <= 60) preview = last;
            }
        }

        void Add(Part? p, string type)
        {
            if (p == null) return;
            result.Add(new MediaSegmentDto
            {
                Id = $"chapter-{type}-{p.Index}",
                Type = type,
                StartTicks = (long)(p.Start * Tps),
                EndTicks = (long)(p.End * Tps),
            });
        }
        Add(recap, "Recap");
        Add(intro, "Intro");
        Add(outro, "Outro");
        Add(preview, "Preview");
        return result;
    }

    /// <summary>
    /// For files without usable chapters: anime openings and endings are ~90 s songs without dialogue (lyrics live in Signs
    /// &amp; Songs tracks or song styles, which <see cref="ReadCues"/> leaves out). The opening is such a gap in the
    /// first part of the episode; the credits the last long gap near the end, or the stretch after the last line.
    /// </summary>
    public static List<MediaSegmentDto> DetectFromDialogue(IReadOnlyList<Cue> cues, double duration, bool anime)
    {
        var result = new List<MediaSegmentDto>();
        if (cues.Count < 40 || duration < 600) return result;
        var sorted = cues.OrderBy(c => c.Start).ToList();

        // Silent stretches: before the first line, between lines, and after the last one.
        var gaps = new List<(double Start, double End)> { (0, sorted[0].Start) };
        double reach = sorted[0].End;
        foreach (var c in sorted.Skip(1))
        {
            if (c.Start > reach) gaps.Add((reach, c.Start));
            reach = Math.Max(reach, c.End);
        }
        gaps.Add((reach, duration));
        static double Len((double Start, double End) g) => g.End - g.Start;

        // Outside anime, quiet stretches mid-episode are usually music or action scenes: only the end credits count.
        var opening = !anime ? null : gaps
            .Where(g => g.Start < Math.Min(duration * 0.35, 480) && Len(g) >= 70 && Len(g) <= 130)
            .OrderBy(g => Math.Abs(Len(g) - 90)).Cast<(double Start, double End)?>().FirstOrDefault();
        var ending = gaps
            .Where(g => g.Start >= duration * 0.6 && g.End >= duration * 0.75 && Len(g) >= 60 && (anime || g.End >= duration - 1)
                        && (Len(g) <= 150 || g.End >= duration - 1)) // the stretch after the last line may also hold a preview
            .OrderByDescending(g => g.Start).Cast<(double Start, double End)?>().FirstOrDefault();

        void Add((double Start, double End)? g, string type)
        {
            if (g is not { } v) return;
            // A little margin: the song starts just after the last line before it and ends just before the next one.
            double start = v.Start <= 0.5 ? 0 : v.Start + 0.5, end = v.End >= duration - 0.5 ? duration : v.End - 0.5;
            result.Add(new MediaSegmentDto { Id = $"dialogue-{type}", Type = type, StartTicks = (long)(start * Tps), EndTicks = (long)(end * Tps) });
        }
        Add(opening, "Intro");
        Add(ending, "Outro");
        return result;
    }

    /// <summary>Dialogue lines (start/end, seconds) of an SRT/VTT/ASS file. Signs, songs and lyrics are left out.</summary>
    public static List<Cue> ReadCues(string path)
    {
        var cues = new List<Cue>();
        try
        {
            var text = File.ReadAllText(path);
            if (path.EndsWith(".ass", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Match m in AssDialogue().Matches(text))
                {
                    if (SignStyle().IsMatch(m.Groups["style"].Value)) continue;
                    // Positioned or drawn lines are typesetting (signs), not dialogue.
                    if (m.Groups["text"].Value.Contains("\\pos(") || m.Groups["text"].Value.Contains("\\p1")) continue;
                    cues.Add(new Cue(ParseTime(m.Groups["start"].Value), ParseTime(m.Groups["end"].Value)));
                }
            }
            else
            {
                foreach (Match m in SrtCue().Matches(text))
                {
                    if (m.Groups["text"].Value.IndexOfAny(['♪', '♫', '♬']) >= 0) continue; // sung lyrics
                    cues.Add(new Cue(ParseTime(m.Groups["start"].Value.Replace(',', '.')), ParseTime(m.Groups["end"].Value.Replace(',', '.'))));
                }
            }
        }
        catch { }
        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        return cues;
    }

    private static double ParseTime(string s)
    {
        var parts = s.Split(':');
        double secs = 0;
        foreach (var p in parts) secs = secs * 60 + double.Parse(p, CultureInfo.InvariantCulture);
        return secs;
    }

    [GeneratedRegex(@"^Dialogue:\s*\d+,(?<start>\d+:\d{2}:\d{2}\.\d+),(?<end>\d+:\d{2}:\d{2}\.\d+),(?<style>[^,]*),(?:[^,]*,){5}(?<text>.*)$", RegexOptions.Multiline)]
    private static partial Regex AssDialogue();
    [GeneratedRegex(@"\b(signs?|songs?|op|ed|karaoke|titles?|kfx|lyrics|romaji|kanji|insert)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SignStyle();
    [GeneratedRegex(@"(?<start>(?:\d{1,2}:)?\d{1,2}:\d{2}[\.,]\d{1,3})\s*-->\s*(?<end>(?:\d{1,2}:)?\d{1,2}:\d{2}[\.,]\d{1,3})[^\r\n]*\r?\n(?<text>(?:[^\r\n]+\r?\n?)*)")]
    private static partial Regex SrtCue();
}
