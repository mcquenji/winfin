using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Winfin.Core;
using Winfin.Jellyfin;

namespace Winfin.Subtitles;

internal static class ProviderHttp
{
    public static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"Winfin v{App.Version}");
        return c;
    }

    public static async Task<JsonDocument> GetJsonAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode}: {Truncate(body)}");
        return JsonDocument.Parse(body);
    }

    public static async Task<byte[]> GetBytesAsync(string url, CancellationToken ct, Action<HttpRequestMessage>? configure = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        configure?.Invoke(req);
        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode} downloading subtitle");
        return await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    public static string Truncate(string s) => s.Length > 200 ? s[..200] : s;

    public static string? Str(this JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static int? Int(this JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
    public static long? Long(this JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : null;
    public static double? Dbl(this JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    public static bool Bool(this JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

// ======================================================================= Jellyfin (server-side plugins)

public sealed class JellyfinSubtitleProvider(JellyfinClient client, SettingsService settings) : ISubtitleProvider
{
    public string Id => "jellyfin";
    public string Name => "Jellyfin server";
    public bool IsEnabled => settings.Current.JellyfinProviderEnabled;
    public bool AttachesOnServer => false;

    public async Task<List<SubtitleCandidate>> SearchAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct)
    {
        var results = await client.SearchRemoteSubtitlesAsync(ctx.Item.Id, language3, false, ct).ConfigureAwait(false);
        return results.Where(r => r.Id != null).Select(r => new SubtitleCandidate
        {
            ProviderId = Id,
            ProviderName = r.ProviderName is string p ? $"Jellyfin · {p}" : Name,
            Id = r.Id!,
            Name = r.Name ?? "",
            Language = Languages.Normalize(r.ThreeLetterISOLanguageName ?? language3),
            Format = r.Format,
            Downloads = r.DownloadCount,
            Rating = r.CommunityRating,
            HashMatch = r.IsHashMatch == true,
            HearingImpaired = r.HearingImpaired == true,
            Forced = r.Forced == true,
            MachineTranslated = r.MachineTranslated == true || r.AiTranslated == true,
            Author = r.Author,
            Comment = r.Comment,
        }).ToList();
    }

    /// <summary>
    /// Fetches the file through the server's provider and returns it, so Winfin shows it immediately and then
    /// stores it via the regular upload (which reports failures, unlike the server-side download endpoint).
    /// </summary>
    public async Task<DownloadedSubtitle?> DownloadAsync(SubtitleCandidate c, SubtitleSearchContext ctx, CancellationToken ct)
    {
        var (data, contentType) = await client.GetRemoteSubtitleFileAsync(c.Id, ct).ConfigureAwait(false);
        var format = !string.IsNullOrWhiteSpace(c.Format) ? c.Format!.ToLowerInvariant() : contentType switch
        {
            "text/x-ssa" or "text/x-ass" => "ass",
            "text/vtt" => "vtt",
            _ => "srt",
        };
        if (format == "subrip") format = "srt";
        var name = $"{(string.IsNullOrWhiteSpace(c.Name) ? "subtitle" : c.Name)}.{format}";
        return SubtitleArchive.Unpack(data, name, c.Language, ctx.Episode, c.HearingImpaired);
    }
}

// ======================================================================= Jimaku (anime, mostly Japanese)

public sealed class JimakuProvider(SettingsService settings) : ISubtitleProvider
{
    private const string Api = "https://jimaku.cc/api";
    public string Id => "jimaku";
    public string Name => "Jimaku";
    public bool IsEnabled => settings.Current.JimakuEnabled && Secrets.Get(Secrets.JimakuKey) != null;
    public bool AttachesOnServer => false;

    private HttpRequestMessage Req(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.TryAddWithoutValidation("Authorization", Secrets.Get(Secrets.JimakuKey));
        return r;
    }

    public async Task<List<SubtitleCandidate>> SearchAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct)
    {
        if (settings.Current.JimakuAnimeOnly && !ctx.IsAnime) return [];
        var entries = await FindEntriesAsync(ctx, ct).ConfigureAwait(false);
        var list = new List<SubtitleCandidate>();
        foreach (var (entryId, entryName) in entries.Take(2))
        {
            string url = $"{Api}/entries/{entryId}/files" + (ctx.IsEpisode && ctx.Episode is int ep ? $"?episode={ep}" : "");
            using var doc = await ProviderHttp.GetJsonAsync(Req(url), ct).ConfigureAwait(false);
            foreach (var f in doc.RootElement.EnumerateArray())
            {
                var name = f.Str("name") ?? "";
                var fileUrl = f.Str("url");
                if (fileUrl == null) continue;
                bool archive = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
                if (!archive && !SubtitleText.IsSubtitleFile(name)) continue;
                var lang = SubtitleText.DetectLanguageFromName(name, "jpn");
                if (lang != Languages.Normalize(language3)) continue;
                list.Add(new SubtitleCandidate
                {
                    ProviderId = Id,
                    ProviderName = Name,
                    Id = fileUrl,
                    Name = name,
                    Comment = entryName,
                    Language = lang,
                    Format = archive ? "archive" : SubtitleText.FormatOf(name),
                    Tag = archive,
                });
            }
        }
        return list;
    }

    private async Task<List<(long id, string name)>> FindEntriesAsync(SubtitleSearchContext ctx, CancellationToken ct)
    {
        var result = new List<(long, string)>();
        async Task Search(string query)
        {
            using var doc = await ProviderHttp.GetJsonAsync(Req($"{Api}/entries/search?anime=true&{query}"), ct).ConfigureAwait(false);
            foreach (var e in doc.RootElement.EnumerateArray())
                if (e.Long("id") is long id && result.All(r => r.Item1 != id))
                    result.Add((id, e.Str("name") ?? ""));
        }

        if (ctx.AniList is string ani && (ctx.Season is null or <= 1)) await Search("anilist_id=" + Uri.EscapeDataString(ani)).ConfigureAwait(false);
        if (result.Count == 0 && ctx.IsEpisode && ctx.Season is > 1)
            await Search("query=" + Uri.EscapeDataString($"{ctx.Title} Season {ctx.Season}")).ConfigureAwait(false);
        if (result.Count == 0) await Search("query=" + Uri.EscapeDataString(ctx.Title)).ConfigureAwait(false);
        return result;
    }

    public async Task<DownloadedSubtitle?> DownloadAsync(SubtitleCandidate c, SubtitleSearchContext ctx, CancellationToken ct)
    {
        var data = await ProviderHttp.GetBytesAsync(c.Id, ct, r => r.Headers.TryAddWithoutValidation("Authorization", Secrets.Get(Secrets.JimakuKey))).ConfigureAwait(false);
        return SubtitleArchive.Unpack(data, c.Name, c.Language, ctx.Episode);
    }
}

// ======================================================================= OpenSubtitles.com

public sealed class OpenSubtitlesProvider(SettingsService settings) : ISubtitleProvider
{
    private string _base = "https://api.opensubtitles.com/api/v1";
    private string? _token;
    private DateTime _tokenTime;

    public string Id => "opensubtitles";
    public string Name => "OpenSubtitles";
    public bool IsEnabled => settings.Current.OpenSubtitlesEnabled && Secrets.Get(Secrets.OpenSubtitlesKey) != null;
    public bool AttachesOnServer => false;

    private HttpRequestMessage Req(HttpMethod m, string path)
    {
        var r = new HttpRequestMessage(m, _base + path);
        r.Headers.TryAddWithoutValidation("Api-Key", Secrets.Get(Secrets.OpenSubtitlesKey));
        r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (_token != null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return r;
    }

    private async Task EnsureLoginAsync(CancellationToken ct)
    {
        var user = settings.Current.OpenSubtitlesUsername;
        var pass = Secrets.Get(Secrets.OpenSubtitlesPassword);
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass)) return;
        if (_token != null && DateTime.UtcNow - _tokenTime < TimeSpan.FromHours(20)) return;
        var req = Req(HttpMethod.Post, "/login");
        req.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = user, ["password"] = pass }, ProviderJson.Default.DictionaryStringString), Encoding.UTF8, "application/json");
        using var doc = await ProviderHttp.GetJsonAsync(req, ct).ConfigureAwait(false);
        _token = doc.RootElement.Str("token");
        _tokenTime = DateTime.UtcNow;
        if (doc.RootElement.Str("base_url") is string b && !string.IsNullOrEmpty(b)) _base = $"https://{b.Replace("https://", "").TrimEnd('/')}/api/v1";
    }

    public async Task<List<SubtitleCandidate>> SearchAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct)
    {
        var lang2 = Languages.To2(language3) ?? language3;
        // Parameters must be lowercase and alphabetically ordered (avoids API redirects).
        var p = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["languages"] = lang2.ToLowerInvariant() };
        if (ctx.MovieHash != null) p["moviehash"] = ctx.MovieHash;
        if (ctx.IsEpisode)
        {
            if (ctx.SeriesTmdb != null) p["parent_tmdb_id"] = ctx.SeriesTmdb;
            else if (ctx.SeriesImdb != null) p["parent_imdb_id"] = ctx.SeriesImdb.TrimStart('t');
            else p["query"] = ctx.Title.ToLowerInvariant();
            if (ctx.Season is int s) p["season_number"] = s.ToString();
            if (ctx.Episode is int e) p["episode_number"] = e.ToString();
        }
        else
        {
            if (ctx.Tmdb != null) p["tmdb_id"] = ctx.Tmdb;
            else if (ctx.Imdb != null) p["imdb_id"] = ctx.Imdb.TrimStart('t');
            else { p["query"] = ctx.Title.ToLowerInvariant(); if (ctx.Year is int y) p["year"] = y.ToString(); }
        }
        string qs = string.Join("&", p.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        using var doc = await ProviderHttp.GetJsonAsync(Req(HttpMethod.Get, "/subtitles?" + qs), ct).ConfigureAwait(false);
        var list = new List<SubtitleCandidate>();
        if (!doc.RootElement.TryGetProperty("data", out var data)) return list;
        foreach (var d in data.EnumerateArray())
        {
            if (!d.TryGetProperty("attributes", out var a)) continue;
            if (!a.TryGetProperty("files", out var files)) continue;
            foreach (var f in files.EnumerateArray())
            {
                if (f.Long("file_id") is not long fileId) continue;
                list.Add(new SubtitleCandidate
                {
                    ProviderId = Id,
                    ProviderName = Name,
                    Id = fileId.ToString(),
                    Name = a.Str("release") ?? f.Str("file_name") ?? "",
                    Language = Languages.Normalize(a.Str("language") ?? lang2),
                    Format = "srt",
                    Downloads = a.Int("download_count"),
                    Rating = a.Dbl("ratings"),
                    HashMatch = a.Bool("moviehash_match"),
                    HearingImpaired = a.Bool("hearing_impaired"),
                    Forced = a.Bool("foreign_parts_only"),
                    MachineTranslated = a.Bool("machine_translated") || a.Bool("ai_translated"),
                    Author = a.TryGetProperty("uploader", out var u) ? u.Str("name") : null,
                });
            }
        }
        return list;
    }

    public async Task<DownloadedSubtitle?> DownloadAsync(SubtitleCandidate c, SubtitleSearchContext ctx, CancellationToken ct)
    {
        try { await EnsureLoginAsync(ct).ConfigureAwait(false); } catch { /* anonymous download still works with a lower quota */ }
        var req = Req(HttpMethod.Post, "/download");
        req.Content = new StringContent($"{{\"file_id\":{long.Parse(c.Id)}}}", Encoding.UTF8, "application/json");
        using var doc = await ProviderHttp.GetJsonAsync(req, ct).ConfigureAwait(false);
        var link = doc.RootElement.Str("link") ?? throw new InvalidOperationException("OpenSubtitles returned no download link (quota exhausted?)");
        var name = doc.RootElement.Str("file_name") ?? "subtitle.srt";
        var bytes = await ProviderHttp.GetBytesAsync(link, ct).ConfigureAwait(false);
        return new DownloadedSubtitle { Data = bytes, Format = SubtitleText.FormatOf(name), Language = c.Language, FileName = name, Forced = c.Forced, HearingImpaired = c.HearingImpaired };
    }
}

// ======================================================================= SubDL

public sealed class SubDlProvider(SettingsService settings) : ISubtitleProvider
{
    public string Id => "subdl";
    public string Name => "SubDL";
    public bool IsEnabled => settings.Current.SubDlEnabled && Secrets.Get(Secrets.SubDlKey) != null;
    public bool AttachesOnServer => false;

    private static string SubDlLang(string lang3) => Languages.Normalize(lang3) switch
    {
        "por" => "BR_PT", "chi" => "ZH", var l => (Languages.To2(l) ?? l).ToUpperInvariant(),
    };

    public async Task<List<SubtitleCandidate>> SearchAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct)
    {
        var sb = new StringBuilder("https://api.subdl.com/api/v1/subtitles?subs_per_page=30");
        sb.Append("&api_key=").Append(Uri.EscapeDataString(Secrets.Get(Secrets.SubDlKey) ?? ""));
        sb.Append("&languages=").Append(SubDlLang(language3));
        sb.Append("&type=").Append(ctx.IsEpisode ? "tv" : "movie");
        string? tmdb = ctx.IsEpisode ? ctx.SeriesTmdb : ctx.Tmdb;
        string? imdb = ctx.IsEpisode ? ctx.SeriesImdb : ctx.Imdb;
        if (tmdb != null) sb.Append("&tmdb_id=").Append(tmdb);
        else if (imdb != null) sb.Append("&imdb_id=").Append(imdb);
        else sb.Append("&film_name=").Append(Uri.EscapeDataString(ctx.Title));
        if (ctx.IsEpisode)
        {
            if (ctx.Season is int s) sb.Append("&season_number=").Append(s);
            if (ctx.Episode is int e) sb.Append("&episode_number=").Append(e);
        }
        using var doc = await ProviderHttp.GetJsonAsync(new HttpRequestMessage(HttpMethod.Get, sb.ToString()), ct).ConfigureAwait(false);
        var list = new List<SubtitleCandidate>();
        if (!doc.RootElement.TryGetProperty("subtitles", out var subs)) return list;
        foreach (var x in subs.EnumerateArray())
        {
            var url = x.Str("url");
            if (url == null) continue;
            list.Add(new SubtitleCandidate
            {
                ProviderId = Id,
                ProviderName = Name,
                Id = url,
                Name = x.Str("release_name") ?? x.Str("name") ?? "",
                Language = Languages.Normalize(x.Str("lang") ?? x.Str("language") ?? language3) is var l && l.Length == 3 ? l : Languages.Normalize(language3),
                Format = "archive",
                HearingImpaired = x.Bool("hi"),
                Author = x.Str("author"),
            });
        }
        return list;
    }

    public async Task<DownloadedSubtitle?> DownloadAsync(SubtitleCandidate c, SubtitleSearchContext ctx, CancellationToken ct)
    {
        var url = c.Id.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? c.Id : "https://dl.subdl.com" + c.Id;
        var data = await ProviderHttp.GetBytesAsync(url, ct).ConfigureAwait(false);
        return SubtitleArchive.Unpack(data, c.Name + ".zip", c.Language, ctx.Episode, c.HearingImpaired);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class ProviderJson : System.Text.Json.Serialization.JsonSerializerContext;
