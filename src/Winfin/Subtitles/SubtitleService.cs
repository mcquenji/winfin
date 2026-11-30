using System.Buffers.Binary;
using System.Diagnostics;
using SharpCompress.Archives;
using Winfin.Core;
using Winfin.Jellyfin;

namespace Winfin.Subtitles;

public static class SubtitleArchive
{
    /// <summary>Returns the subtitle file itself, or the best match for <paramref name="episode"/> inside a zip/rar/7z archive.</summary>
    public static DownloadedSubtitle Unpack(byte[] data, string name, string language, int? episode, bool hearingImpaired = false)
    {
        if (!LooksLikeArchive(data))
            return new DownloadedSubtitle { Data = data, Format = SubtitleText.FormatOf(name), Language = language, FileName = name, HearingImpaired = hearingImpaired };

        using var ms = new MemoryStream(data);
        using var archive = ArchiveFactory.Open(ms);
        var files = archive.Entries.Where(e => !e.IsDirectory && e.Key != null && SubtitleText.IsSubtitleFile(e.Key)).ToList();
        if (files.Count == 0) throw new InvalidDataException("Archive contains no subtitle files");

        var best = files
            .OrderByDescending(e => episode is int ep && SubtitleText.EpisodeNumbers(e.Key!).Contains(ep) ? 1 : 0)
            .ThenBy(e => Path.GetExtension(e.Key!).ToLowerInvariant() switch { ".ass" => 0, ".ssa" => 1, ".srt" => 2, _ => 3 })
            .ThenByDescending(e => e.Size)
            .First();
        if (episode is int epn && files.Count > 1 && !SubtitleText.EpisodeNumbers(best.Key!).Contains(epn))
            throw new InvalidDataException($"Archive has {files.Count} subtitles but none for episode {epn}");

        using var es = best.OpenEntryStream();
        using var outMs = new MemoryStream();
        es.CopyTo(outMs);
        var fileName = Path.GetFileName(best.Key!);
        return new DownloadedSubtitle
        {
            Data = outMs.ToArray(),
            Format = SubtitleText.FormatOf(fileName),
            Language = SubtitleText.DetectLanguageFromName(fileName, language),
            FileName = fileName,
            HearingImpaired = hearingImpaired,
        };
    }

    private static bool LooksLikeArchive(byte[] d) =>
        d.Length > 4 && ((d[0] == 'P' && d[1] == 'K') || (d[0] == 'R' && d[1] == 'a' && d[2] == 'r') || (d[0] == '7' && d[1] == 'z' && d[2] == 0xBC));
}

public sealed class SubtitleAttachResult
{
    /// <summary>Local file or server URL that mpv should load.</summary>
    public required string Source { get; init; }
    public required string Language { get; init; }
    public string Title { get; init; } = "Downloaded";
    public bool UploadedToJellyfin { get; init; }
    public string? UploadError { get; init; }
}

/// <summary>Searches all providers, downloads, uploads results to Jellyfin and hands mpv something to load.</summary>
public sealed class SubtitleService
{
    private readonly JellyfinClient _client;
    private readonly SettingsService _settings;
    public IReadOnlyList<ISubtitleProvider> Providers { get; }
    private readonly HashSet<string> _autoTried = new();
    private readonly Dictionary<string, List<SubtitleAttachResult>> _local = new();

    /// <summary>
    /// Remembers a subtitle that was downloaded outside the player and only exists locally (not saved to
    /// Jellyfin), so the player loads it the next time this item plays in this session.
    /// </summary>
    public void RememberLocal(string itemId, SubtitleAttachResult result)
    {
        if (!_local.TryGetValue(itemId, out var list)) _local[itemId] = list = [];
        list.Add(result);
    }

    public IReadOnlyList<SubtitleAttachResult> LocalFor(string itemId) => _local.TryGetValue(itemId, out var list) ? list : [];

    public SubtitleService(JellyfinClient client, SettingsService settings)
    {
        _client = client;
        _settings = settings;
        Providers =
        [
            new JellyfinSubtitleProvider(client, settings),
            new JimakuProvider(settings),
            new OpenSubtitlesProvider(settings),
            new SubDlProvider(settings),
        ];
    }

    public static string CacheDirectory { get; } = Path.Combine(SettingsService.DataDirectory, "subtitles");

    private IEnumerable<ISubtitleProvider> OrderedEnabled()
        => Providers.Where(p => p.IsEnabled).OrderBy(p => { int i = _settings.Current.ProviderOrder.IndexOf(p.Id); return i < 0 ? 99 : i; });

    public static bool DetectAnime(BaseItemDto item, BaseItemDto? series)
    {
        static bool Check(BaseItemDto? i) => i != null && (
            i.Genres?.Any(g => g.Equals("Anime", StringComparison.OrdinalIgnoreCase)) == true ||
            i.ProviderId("AniList") != null || i.ProviderId("AniDB") != null || i.ProviderId("Kitsu") != null || i.ProviderId("MyAnimeList") != null ||
            (i.Path?.Contains("anime", StringComparison.OrdinalIgnoreCase) ?? false));
        return Check(item) || Check(series) ||
            (item.MediaSources?.FirstOrDefault()?.Path?.Contains("anime", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public async Task<SubtitleSearchContext> CreateContextAsync(BaseItemDto item, MediaSourceInfo? source, string? streamUrl, CancellationToken ct)
    {
        BaseItemDto? series = null;
        if (item.IsEpisode && item.SeriesId != null)
            try { series = await _client.GetItemAsync(item.SeriesId, ct).ConfigureAwait(false); } catch { }
        source ??= item.MediaSources?.FirstOrDefault();
        var ctx = new SubtitleSearchContext
        {
            Item = item,
            Series = series,
            Source = source,
            StreamUrl = streamUrl ?? (source != null ? _client.GetDirectStreamUrl(item.Id, source, null) : null),
            IsAnime = DetectAnime(item, series),
        };
        if (_settings.Current.OpenSubtitlesEnabled && ctx.StreamUrl != null && source?.Size is long size && size > 131072)
        {
            try { ctx.MovieHash = await ComputeMovieHashAsync(ctx.StreamUrl, size, ct).ConfigureAwait(false); }
            catch (Exception e) { Debug.WriteLine("[subs] moviehash failed: " + e.Message); }
        }
        return ctx;
    }

    /// <summary>OpenSubtitles hash: size + 64-bit sums of the first and last 64 KiB. Only 128 KiB are read from the server.</summary>
    private async Task<string> ComputeMovieHashAsync(string url, long size, CancellationToken ct)
    {
        const int chunk = 65536;
        var head = await _client.ReadRangeAsync(url, 0, chunk, ct).ConfigureAwait(false);
        var tail = await _client.ReadRangeAsync(url, size - chunk, chunk, ct).ConfigureAwait(false);
        ulong hash = (ulong)size;
        for (int i = 0; i + 8 <= head.Length; i += 8) hash += BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(i));
        for (int i = 0; i + 8 <= tail.Length; i += 8) hash += BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(i));
        return hash.ToString("x16");
    }

    public sealed record ProviderSearchResult(ISubtitleProvider Provider, List<SubtitleCandidate> Results, string? Error);

    public async Task<List<ProviderSearchResult>> SearchAllAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct)
    {
        var tasks = OrderedEnabled().Select(async p =>
        {
            try
            {
                var r = await p.SearchAsync(ctx, language3, ct).ConfigureAwait(false);
                foreach (var c in r) c.Score = Score(c, ctx);
                return new ProviderSearchResult(p, r.OrderByDescending(c => c.Score).ToList(), null);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new ProviderSearchResult(p, [], e.Message);
            }
        });
        return [.. await Task.WhenAll(tasks).ConfigureAwait(false)];
    }

    private double Score(SubtitleCandidate c, SubtitleSearchContext ctx)
    {
        double s = 0;
        if (c.HashMatch) s += 100;
        s += 50 * SubtitleText.NameSimilarity(c.Name, ctx.FileName);
        if (ctx.Episode is int ep)
        {
            var eps = SubtitleText.EpisodeNumbers(c.Name);
            if (eps.Contains(ep)) s += 25;
            else if (eps.Count > 0 && c.ProviderId != "jellyfin") s -= 40;
        }
        if (c.Downloads is int d && d > 0) s += Math.Min(10, Math.Log10(d) * 2.5);
        if (c.Rating is double r) s += Math.Min(5, r / 2);
        if (c.MachineTranslated) s -= 60;
        if (c.Forced) s -= 30;
        if (_settings.Current.AvoidHearingImpaired && c.HearingImpaired) s -= 8;
        if (c.Format is "ass" or "ssa") s += _settings.Current.PreferStyledSubtitles ? 8 : 0;
        return s;
    }

    private static string StreamKey(MediaStream m) => m.Path ?? $"{m.Index}:{m.Language}:{m.Codec}";

    private static HashSet<string> ExternalSubtitleKeys(BaseItemDto item, string? sourceId)
    {
        var src = item.MediaSources?.FirstOrDefault(m => m.Id == sourceId) ?? item.MediaSources?.FirstOrDefault();
        return src?.MediaStreams.Where(m => m.Type == "Subtitle" && m.IsExternal).Select(StreamKey).ToHashSet() ?? [];
    }

    /// <summary>Downloads a candidate, stores it in Jellyfin (upload or server-side download) and returns what mpv should load.</summary>
    public async Task<SubtitleAttachResult> DownloadAsync(SubtitleCandidate c, SubtitleSearchContext ctx, CancellationToken ct)
    {
        var provider = Providers.First(p => p.Id == c.ProviderId);

        // Remember which external subtitles already exist so the newly added one can be identified afterwards.
        HashSet<string> before = [];
        if (provider.AttachesOnServer)
        {
            var current = await _client.GetItemAsync(ctx.Item.Id, ct).ConfigureAwait(false);
            before = ExternalSubtitleKeys(current, ctx.Source?.Id);
        }

        var sub = await provider.DownloadAsync(c, ctx, ct).ConfigureAwait(false);

        if (sub == null)
        {
            // The server saved the file and refreshes the item in the background: wait for the new stream to appear.
            for (int attempt = 0; attempt < 30; attempt++)
            {
                await Task.Delay(attempt == 0 ? 500 : 1000, ct).ConfigureAwait(false);
                var refreshed = await _client.GetItemAsync(ctx.Item.Id, ct).ConfigureAwait(false);
                var src = refreshed.MediaSources?.FirstOrDefault(m => m.Id == ctx.Source?.Id) ?? refreshed.MediaSources?.FirstOrDefault();
                var added = src?.MediaStreams
                    .Where(m => m.Type == "Subtitle" && m.IsExternal && !before.Contains(StreamKey(m)))
                    .OrderByDescending(m => Languages.Same(m.Language, c.Language))
                    .FirstOrDefault();
                if (src?.Id != null && added != null)
                    return new SubtitleAttachResult
                    {
                        Source = _client.GetSubtitleUrl(ctx.Item.Id, src.Id, added),
                        Language = Languages.Normalize(added.Language ?? c.Language),
                        Title = c.ProviderName,
                        UploadedToJellyfin = true,
                    };
            }
            throw new InvalidOperationException("Jellyfin downloaded the subtitle, but it hasn't appeared on the item yet. It will be there the next time you play this.");
        }

        Directory.CreateDirectory(CacheDirectory);
        var safe = string.Concat(Path.GetFileNameWithoutExtension(sub.FileName).Split(Path.GetInvalidFileNameChars()));
        if (safe.Length > 80) safe = safe[..80];
        var local = Path.Combine(CacheDirectory, $"{ctx.Item.Id}.{sub.Language}.{safe}.{sub.Format}");
        await File.WriteAllBytesAsync(local, sub.Data, ct).ConfigureAwait(false);

        bool uploaded = false; string? uploadError = null;
        if (_settings.Current.UploadDownloadedSubtitles)
        {
            try
            {
                await _client.UploadSubtitleAsync(ctx.Item.Id, sub.Language, sub.Format, sub.Data, sub.Forced, sub.HearingImpaired, ct).ConfigureAwait(false);
                uploaded = true;
            }
            catch (JellyfinException e) when (e.Status is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
            {
                uploadError = "Your Jellyfin user isn't allowed to manage subtitles, so it was only loaded locally.";
            }
            catch (Exception e)
            {
                uploadError = "Upload to Jellyfin failed: " + e.Message;
            }
        }
        return new SubtitleAttachResult { Source = local, Language = sub.Language, Title = $"{c.ProviderName}", UploadedToJellyfin = uploaded, UploadError = uploadError };
    }

    /// <summary>
    /// Tries providers in the user's order and attaches the best acceptable match. Each item is only tried once per app session.
    /// </summary>
    public async Task<SubtitleAttachResult?> AutoDownloadAsync(SubtitleSearchContext ctx, string language3, CancellationToken ct)
    {
        if (!_settings.Current.AutoDownloadSubtitles) return null;
        lock (_autoTried) if (!_autoTried.Add(ctx.Item.Id + ":" + language3)) return null;

        foreach (var p in OrderedEnabled())
        {
            List<SubtitleCandidate> results;
            try { results = await p.SearchAsync(ctx, language3, ct).ConfigureAwait(false); }
            catch (Exception e) when (!ct.IsCancellationRequested) { Log.Warn($"Subtitle search on {p.Id} failed: {e.Message}"); continue; }
            foreach (var c in results) c.Score = Score(c, ctx);
            // Acceptable: not machine translated, not forced-only, and for episodes not clearly a different episode.
            foreach (var best in results.Where(c => c.Score > -10 && !c.MachineTranslated && !c.Forced).OrderByDescending(c => c.Score).Take(2))
            {
                try { return await DownloadAsync(best, ctx, ct).ConfigureAwait(false); }
                catch (Exception e) when (!ct.IsCancellationRequested) { Log.Warn($"Subtitle download from {p.Id} failed: {e.Message}"); }
            }
        }
        return null;
    }
}
