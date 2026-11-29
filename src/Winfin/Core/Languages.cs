namespace Winfin.Core;

public sealed record Language(string Code3, string Code2, string Name, string? AltCode3 = null)
{
    public override string ToString() => Name;
    public string Display => $"{Name} ({Code3})";
}

/// <summary>ISO 639 helpers. Canonical codes are ISO 639-2/B (what Matroska and Jellyfin mostly use).</summary>
public static class Languages
{
    public static readonly IReadOnlyList<Language> All =
    [
        new("eng", "en", "English"),
        new("jpn", "ja", "Japanese"),
        new("ger", "de", "German", "deu"),
        new("fre", "fr", "French", "fra"),
        new("spa", "es", "Spanish"),
        new("ita", "it", "Italian"),
        new("por", "pt", "Portuguese"),
        new("rus", "ru", "Russian"),
        new("chi", "zh", "Chinese", "zho"),
        new("kor", "ko", "Korean"),
        new("ara", "ar", "Arabic"),
        new("hin", "hi", "Hindi"),
        new("dut", "nl", "Dutch", "nld"),
        new("pol", "pl", "Polish"),
        new("tur", "tr", "Turkish"),
        new("swe", "sv", "Swedish"),
        new("nor", "no", "Norwegian"),
        new("nob", "nb", "Norwegian Bokmål"),
        new("dan", "da", "Danish"),
        new("fin", "fi", "Finnish"),
        new("cze", "cs", "Czech", "ces"),
        new("slo", "sk", "Slovak", "slk"),
        new("hun", "hu", "Hungarian"),
        new("rum", "ro", "Romanian", "ron"),
        new("bul", "bg", "Bulgarian"),
        new("gre", "el", "Greek", "ell"),
        new("heb", "he", "Hebrew"),
        new("ukr", "uk", "Ukrainian"),
        new("hrv", "hr", "Croatian"),
        new("srp", "sr", "Serbian"),
        new("slv", "sl", "Slovenian"),
        new("est", "et", "Estonian"),
        new("lav", "lv", "Latvian"),
        new("lit", "lt", "Lithuanian"),
        new("ice", "is", "Icelandic", "isl"),
        new("tha", "th", "Thai"),
        new("vie", "vi", "Vietnamese"),
        new("ind", "id", "Indonesian"),
        new("may", "ms", "Malay", "msa"),
        new("fil", "tl", "Filipino", "tgl"),
        new("per", "fa", "Persian", "fas"),
        new("urd", "ur", "Urdu"),
        new("ben", "bn", "Bengali"),
        new("tam", "ta", "Tamil"),
        new("tel", "te", "Telugu"),
        new("cat", "ca", "Catalan"),
        new("baq", "eu", "Basque", "eus"),
        new("glg", "gl", "Galician"),
        new("wel", "cy", "Welsh", "cym"),
        new("gle", "ga", "Irish"),
        new("afr", "af", "Afrikaans"),
        new("swa", "sw", "Swahili"),
        new("lat", "la", "Latin"),
        new("epo", "eo", "Esperanto"),
    ];

    private static readonly Dictionary<string, Language> Lookup = Build();

    private static Dictionary<string, Language> Build()
    {
        var d = new Dictionary<string, Language>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in All)
        {
            d[l.Code3] = l;
            d[l.Code2] = l;
            d[l.Name] = l;
            if (l.AltCode3 != null) d[l.AltCode3] = l;
        }
        // Common non-standard tags seen in the wild.
        d["jp"] = d["jpn"]; d["jap"] = d["jpn"];
        d["cn"] = d["chi"]; d["zh-cn"] = d["chi"]; d["zh-tw"] = d["chi"]; d["zh-hans"] = d["chi"]; d["zh-hant"] = d["chi"]; d["cmn"] = d["chi"];
        d["pt-br"] = d["por"]; d["pob"] = d["por"]; d["es-419"] = d["spa"]; d["es-mx"] = d["spa"]; d["ea"] = d["spa"];
        d["en-us"] = d["eng"]; d["en-gb"] = d["eng"];
        return d;
    }

    public static Language? Find(string? codeOrName)
    {
        if (string.IsNullOrWhiteSpace(codeOrName)) return null;
        var key = codeOrName.Trim();
        if (Lookup.TryGetValue(key, out var l)) return l;
        int dash = key.IndexOfAny(['-', '_']);
        if (dash > 0 && Lookup.TryGetValue(key[..dash], out l)) return l;
        return null;
    }

    /// <summary>Canonical 3-letter code, or the lower-cased input if unknown ("und" for empty).</summary>
    public static string Normalize(string? codeOrName)
        => Find(codeOrName)?.Code3 ?? (string.IsNullOrWhiteSpace(codeOrName) ? "und" : codeOrName.Trim().ToLowerInvariant());

    public static bool Same(string? a, string? b) => Normalize(a) == Normalize(b);

    public static string DisplayName(string? code) => Find(code)?.Name ?? (string.IsNullOrWhiteSpace(code) || code == "und" ? "Unknown" : code);

    public static string? To2(string? code) => Find(code)?.Code2;
}
