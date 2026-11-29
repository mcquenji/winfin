using System.Security.Cryptography;
using System.Text;
using Winfin.Core;
using Winfin.Jellyfin;

namespace Winfin.Subtitles;

/// <summary>
/// Local cache of subtitle files stored on the server. Jellyfin runs every text subtitle through its encoder when
/// serving it, which can take many seconds per file on a slow server; caching makes replays instant, and the
/// next episode's subtitles are prefetched while the current one plays.
/// </summary>
public static class SubtitleCache
{
    private static readonly string Dir = Path.Combine(SettingsService.DataDirectory, "subtitle-cache");
    private static readonly SemaphoreSlim Gate = new(4); // be gentle with the server

    static SubtitleCache()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in new DirectoryInfo(Dir).GetFiles().Where(f => f.LastAccessTimeUtc < DateTime.UtcNow.AddDays(-30))) f.Delete();
        }
        catch { }
    }

    /// <summary>Text subtitles are cached; image subtitles (PGS/VobSub) are served raw and quickly, so stream those.</summary>
    public static bool IsCacheable(MediaStream s) => s.IsTextSubtitleStream;

    private static string KeyPath(string itemId, MediaStream s)
    {
        var raw = $"{itemId}|{s.Index}|{s.Path}|{s.Codec}|{s.Language}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..24].ToLowerInvariant();
        var ext = Path.GetExtension(s.Path ?? "").TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = s.Codec?.ToLowerInvariant() switch { "subrip" => "srt", "webvtt" => "vtt", null or "" => "srt", var c => c };
        return Path.Combine(Dir, $"{hash}.{ext}");
    }

    /// <summary>Returns a local file for the stream, downloading it from the server if needed.</summary>
    public static async Task<string> GetAsync(JellyfinClient client, string itemId, string mediaSourceId, MediaStream s, CancellationToken ct)
    {
        var path = KeyPath(itemId, s);
        if (File.Exists(path))
        {
            try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
            return path;
        }
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(path)) return path;
            var data = await client.GetBytesAsync(client.GetSubtitleUrl(itemId, mediaSourceId, s), ct).ConfigureAwait(false);
            var tmp = path + ".part";
            await File.WriteAllBytesAsync(tmp, data, ct).ConfigureAwait(false);
            File.Move(tmp, path, true);
            return path;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Downloads the server-side text subtitles of an item in the background (used for the next episode).</summary>
    public static async Task PrefetchAsync(JellyfinClient client, string itemId, CancellationToken ct)
    {
        try
        {
            var item = await client.GetItemAsync(itemId, ct).ConfigureAwait(false);
            var source = item.MediaSources?.FirstOrDefault();
            if (source?.Id == null) return;
            foreach (var s in source.MediaStreams.Where(m => m.Type == "Subtitle" && m.IsExternal && IsCacheable(m)))
                await GetAsync(client, itemId, source.Id, s, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn("Subtitle prefetch failed: " + e.Message); }
    }
}
