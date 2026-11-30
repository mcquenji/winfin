using System.Globalization;
using System.Text.RegularExpressions;
using Winfin.Jellyfin;

namespace Winfin.Player;

/// <summary>
/// Finds intro / credits / preview / recap sections from a file's chapters when the server has no media segments.
/// <list type="number">
/// <item>Chapter names ("Opening", "OP", "ED", "Credits", "Preview", "Recap", ...).</item>
/// <item>Unnamed chapters ("Chapter 1..7"): anime openings and endings are almost always 80–100 s long. The intro is
/// such a chapter near the start, the credits one near the end, and a short final chapter after the credits is the
/// next-episode preview.</item>
/// <item>When a text subtitle with dialogue is available locally, chapters full of dialogue are rejected and
/// dialogue-free chapters of a plausible length are accepted (songs are usually only in Signs &amp; Songs tracks).</item>
/// </list>
/// </summary>
public static partial class ChapterSegments
{
    private const long Tps = 10_000_000;

    [GeneratedRegex(@"^\s*(op(\s*\d+)?|opening(\s*(theme|song|credits))?|intro(duction)?|oped|opening\s*\d*)\s*$|\b(opening|intro)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IntroName();
    [GeneratedRegex(@"^\s*(ed(\s*\d+)?|ending(\s*(theme|song|credits))?|credits|outro|end\s*credits)\s*$|\b(ending|credits|outro)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OutroName();
    [GeneratedRegex(@"preview|next\s*(episode|time)|yokoku|予告", RegexOptions.IgnoreCase)]
    private static partial Regex PreviewName();
    [GeneratedRegex(@"recap|previously|summary|zusammenfassung", RegexOptions.IgnoreCase)]
    private static partial Regex RecapName();

    private sealed record Part(int Index, double Start, double End, string? Title)
    {
        public double Length => End - Start;
    }

    /// <param name="dialogueLines">Number of dialogue lines between two times, or null when unknown.</param>
    public static List<MediaSegmentDto> Detect(IReadOnlyList<Chapter> chapters, double duration, Func<double, double, int>? dialogueLines = null)
    {
        var result = new List<MediaSegmentDto>();
        if (chapters.Count < 3 || duration < 600) return result;
        var parts = chapters.OrderBy(c => c.Time).Select((c, i) => (c, i)).ToList()
            .Select(x => new Part(x.i, x.c.Time, x.i + 1 < chapters.Count ? chapters.OrderBy(c => c.Time).ElementAt(x.i + 1).Time : duration, x.c.Title))
            .Where(p => p.Length > 1).ToList();
        if (parts.Count < 3) return result;

        // Names alone aren't enough: an opening sits in the first half and credits in the second. Otherwise a chapter
        // like "Opening Credits" counts as the credits, or a stray "Intro" at the end makes auto-skip jump to the end.
        double half = duration / 2;
        Part? intro = parts.FirstOrDefault(p => p.Title != null && IntroName().IsMatch(p.Title) && p.Length < 240 && p.Start < half);
        Part? outro = parts.LastOrDefault(p => p.Title != null && OutroName().IsMatch(p.Title) && p.Length < 300 && p.End > half && p != intro);
        Part? preview = parts.LastOrDefault(p => p.Title != null && PreviewName().IsMatch(p.Title) && p.Length < 120 && p.Start > half);
        Part? recap = parts.FirstOrDefault(p => p.Title != null && RecapName().IsMatch(p.Title) && p.Length < 300 && p.Start < half);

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

        double Closeness(Part p) => Math.Abs(p.Length - 90);

        intro ??= parts
            .Where(p => p.Start < Math.Min(duration * 0.4, 600) && p != outro && LooksLikeSong(p, 70, 115))
            .OrderBy(Closeness).FirstOrDefault();

        outro ??= parts
            .Where(p => p.End >= duration * 0.6 && p != intro && LooksLikeSong(p, 70, 135))
            .OrderByDescending(p => p.Start).FirstOrDefault();

        if (preview == null && outro != null)
        {
            var last = parts[^1];
            if (last != outro && last.Start >= outro.End - 1 && last.Length <= 60) preview = last;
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

    /// <summary>Dialogue cue start times (seconds) from an SRT/VTT/ASS file. Signs/songs styles in ASS are skipped.</summary>
    public static List<double> ReadCueTimes(string path)
    {
        var times = new List<double>();
        try
        {
            var text = File.ReadAllText(path);
            if (path.EndsWith(".ass", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Match m in AssDialogue().Matches(text))
                {
                    var style = m.Groups["style"].Value;
                    if (SignStyle().IsMatch(style)) continue;
                    times.Add(ParseTime(m.Groups["start"].Value));
                }
            }
            else
            {
                foreach (Match m in SrtTime().Matches(text)) times.Add(ParseTime(m.Groups[1].Value.Replace(',', '.')));
            }
        }
        catch { }
        times.Sort();
        return times;
    }

    private static double ParseTime(string s)
    {
        var parts = s.Split(':');
        double secs = 0;
        foreach (var p in parts) secs = secs * 60 + double.Parse(p, CultureInfo.InvariantCulture);
        return secs;
    }

    [GeneratedRegex(@"^Dialogue:\s*\d+,(?<start>\d+:\d{2}:\d{2}\.\d+),[^,]*,(?<style>[^,]*),", RegexOptions.Multiline)]
    private static partial Regex AssDialogue();
    [GeneratedRegex(@"\b(signs?|songs?|op|ed|karaoke|titles?|kfx|lyrics|romaji|kanji)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SignStyle();
    [GeneratedRegex(@"(\d{1,2}:\d{2}:\d{2}[\.,]\d{1,3})\s*-->")]
    private static partial Regex SrtTime();
}
