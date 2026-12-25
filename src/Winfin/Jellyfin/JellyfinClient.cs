using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization.Metadata;

namespace Winfin.Jellyfin;

public sealed class JellyfinException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>Minimal, allocation-conscious Jellyfin REST client (server 10.10+).</summary>
public sealed class JellyfinClient
{
    public const string ClientName = "Winfin";

    /// <summary>Fields requested for list/grid views (kept small to reduce server work).</summary>
    public const string ListFields = "PrimaryImageAspectRatio,ProductionYear,ChildCount,RecursiveItemCount";
    /// <summary>Fields requested for a detail page.</summary>
    public const string DetailFields = "Overview,Genres,Studios,People,Taglines,ProviderIds,MediaSources,MediaStreams,Chapters,Trickplay,Path,PrimaryImageAspectRatio,ChildCount,RecursiveItemCount,ParentId";

    private readonly HttpClient _http;
    private static readonly JellyfinJsonContext Json = JellyfinJsonContext.Default;

    public Uri? BaseUri { get; private set; }
    public string? AccessToken { get; private set; }
    public string? UserId { get; private set; }
    public UserDto? User { get; set; }
    public string DeviceId { get; }
    public string DeviceName { get; }
    public string ClientVersion { get; }

    public bool IsAuthenticated => BaseUri != null && AccessToken != null && UserId != null;
    public string Base => BaseUri!.ToString().TrimEnd('/');

    public JellyfinClient(string deviceId, string deviceName, string clientVersion)
    {
        DeviceId = deviceId;
        DeviceName = deviceName;
        ClientVersion = clientVersion;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 8,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public void Configure(Uri baseUri, string? token, string? userId)
    {
        BaseUri = baseUri;
        AccessToken = token;
        UserId = userId;
    }

    public void SignOutLocal()
    {
        AccessToken = null;
        UserId = null;
        User = null;
    }

    public string AuthorizationHeader
    {
        get
        {
            var sb = new StringBuilder("MediaBrowser ");
            sb.Append("Client=\"").Append(ClientName).Append("\", ");
            sb.Append("Device=\"").Append(Uri.EscapeDataString(DeviceName)).Append("\", ");
            sb.Append("DeviceId=\"").Append(DeviceId).Append("\", ");
            sb.Append("Version=\"").Append(ClientVersion).Append('"');
            if (AccessToken != null) sb.Append(", Token=\"").Append(AccessToken).Append('"');
            return sb.ToString();
        }
    }

    /// <summary>Header value safe for mpv's comma-separated http-header-fields option (token only, no commas).</summary>
    public string MpvAuthHeader => $"Authorization: MediaBrowser Token=\"{AccessToken}\"";

    // ------------------------------------------------------------------ plumbing

    private HttpRequestMessage Req(HttpMethod method, string path)
    {
        var req = new HttpRequestMessage(method, Base + path);
        req.Headers.TryAddWithoutValidation("Authorization", AuthorizationHeader);
        return req;
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage req, JsonTypeInfo<T> type, CancellationToken ct)
    {
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
        await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return (await System.Text.Json.JsonSerializer.DeserializeAsync(s, type, ct).ConfigureAwait(false))!;
    }

    private async Task SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
    }

    private static async Task EnsureOk(HttpResponseMessage res)
    {
        if (res.IsSuccessStatusCode) return;
        string body = "";
        try { body = await res.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
        if (body.Length > 300) body = body[..300];
        throw new JellyfinException($"{(int)res.StatusCode} {res.ReasonPhrase}{(body.Length > 0 ? ": " + body : "")}", res.StatusCode);
    }

    private Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct = default) => SendAsync(Req(HttpMethod.Get, path), type, ct);

    private Task<TRes> PostAsync<TReq, TRes>(string path, TReq body, JsonTypeInfo<TReq> reqType, JsonTypeInfo<TRes> resType, CancellationToken ct = default)
    {
        var req = Req(HttpMethod.Post, path);
        req.Content = JsonContent.Create(body, reqType);
        return SendAsync(req, resType, ct);
    }

    private Task PostAsync<TReq>(string path, TReq body, JsonTypeInfo<TReq> reqType, CancellationToken ct = default)
    {
        var req = Req(HttpMethod.Post, path);
        req.Content = JsonContent.Create(body, reqType);
        return SendAsync(req, ct);
    }

    private static string Q(string s) => Uri.EscapeDataString(s);

    // ------------------------------------------------------------------ server / auth

    /// <summary>Normalizes user input ("media.example.com", "192.168.1.5:8096") and probes https then http.</summary>
    public async Task<(Uri uri, PublicSystemInfo info)> ResolveServerAsync(string input, CancellationToken ct = default)
    {
        input = input.Trim().TrimEnd('/');
        var candidates = new List<string>();
        if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            candidates.Add(input);
        else
        {
            candidates.Add("https://" + input);
            candidates.Add("http://" + input);
            if (!input.Contains(':')) candidates.Add("http://" + input + ":8096");
        }
        Exception? last = null;
        foreach (var c in candidates)
        {
            try
            {
                var uri = new Uri(c + "/");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                using var res = await _http.GetAsync(new Uri(uri, "System/Info/Public"), cts.Token).ConfigureAwait(false);
                await EnsureOk(res).ConfigureAwait(false);
                var info = await res.Content.ReadFromJsonAsync(Json.PublicSystemInfo, cts.Token).ConfigureAwait(false);
                if (info?.Id != null) return (uri, info);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                last = e;
            }
        }
        throw new JellyfinException("Could not reach a Jellyfin server at that address. " + (last?.Message ?? ""));
    }

    public async Task<AuthenticationResult> AuthenticateAsync(string username, string password, CancellationToken ct = default)
    {
        AccessToken = null;
        var res = await PostAsync("/Users/AuthenticateByName", new AuthenticateByNameRequest { Username = username, Pw = password },
            Json.AuthenticateByNameRequest, Json.AuthenticationResult, ct).ConfigureAwait(false);
        ApplyAuth(res);
        return res;
    }

    public async Task<bool> IsQuickConnectEnabledAsync(CancellationToken ct = default)
    {
        try { return await GetAsync("/QuickConnect/Enabled", Json.Boolean, ct).ConfigureAwait(false); }
        catch { return false; }
    }

    public Task<QuickConnectResult> QuickConnectInitiateAsync(CancellationToken ct = default)
        => SendAsync(Req(HttpMethod.Post, "/QuickConnect/Initiate"), Json.QuickConnectResult, ct);

    public Task<QuickConnectResult> QuickConnectStateAsync(string secret, CancellationToken ct = default)
        => GetAsync("/QuickConnect/Connect?secret=" + Q(secret), Json.QuickConnectResult, ct);

    public async Task<AuthenticationResult> AuthenticateWithQuickConnectAsync(string secret, CancellationToken ct = default)
    {
        var res = await PostAsync("/Users/AuthenticateWithQuickConnect", new QuickConnectAuthRequest { Secret = secret },
            Json.QuickConnectAuthRequest, Json.AuthenticationResult, ct).ConfigureAwait(false);
        ApplyAuth(res);
        return res;
    }

    private void ApplyAuth(AuthenticationResult res)
    {
        AccessToken = res.AccessToken ?? throw new JellyfinException("Server returned no access token");
        UserId = res.User?.Id;
        User = res.User;
    }

    public async Task<UserDto> GetCurrentUserAsync(CancellationToken ct = default)
    {
        User = await GetAsync("/Users/Me", Json.UserDto, ct).ConfigureAwait(false);
        UserId = User.Id;
        return User;
    }

    public async Task LogoutAsync()
    {
        try { await SendAsync(Req(HttpMethod.Post, "/Sessions/Logout"), default).ConfigureAwait(false); } catch { }
        SignOutLocal();
    }

    public Task ReportCapabilitiesAsync(CancellationToken ct = default)
        => PostAsync("/Sessions/Capabilities/Full", new ClientCapabilitiesDto(), Json.ClientCapabilitiesDto, ct);

    // ------------------------------------------------------------------ browsing

    public Task<ItemsResult> GetUserViewsAsync(CancellationToken ct = default)
        => GetAsync($"/UserViews?userId={UserId}", Json.ItemsResult, ct);

    public Task<ItemsResult> GetResumeAsync(int limit = 16, string? parentId = null, CancellationToken ct = default)
        => GetAsync($"/UserItems/Resume?userId={UserId}&limit={limit}&mediaTypes=Video&fields={ListFields}&enableImageTypes=Primary,Backdrop,Thumb&imageTypeLimit=1" + (parentId != null ? "&parentId=" + parentId : ""), Json.ItemsResult, ct);

    public Task<ItemsResult> GetNextUpAsync(int limit = 16, string? seriesId = null, CancellationToken ct = default)
        => GetAsync($"/Shows/NextUp?userId={UserId}&limit={limit}&fields={ListFields}&enableImageTypes=Primary,Backdrop,Thumb&imageTypeLimit=1&enableResumable=false&enableRewatching=false"
            + (seriesId != null ? "&seriesId=" + seriesId : ""), Json.ItemsResult, ct);

    public Task<List<BaseItemDto>> GetLatestAsync(string parentId, int limit = 16, CancellationToken ct = default)
        => GetAsync($"/Items/Latest?userId={UserId}&parentId={parentId}&limit={limit}&fields={ListFields}&enableImageTypes=Primary,Backdrop,Thumb&imageTypeLimit=1&groupItems=true", Json.ListBaseItemDto, ct);

    public Task<BaseItemDto> GetItemAsync(string id, CancellationToken ct = default)
        => GetAsync($"/Items/{id}?userId={UserId}&fields={DetailFields}", Json.BaseItemDto, ct);

    public sealed record ItemQuery
    {
        public string? ParentId { get; init; }
        public string? IncludeItemTypes { get; init; }
        public bool Recursive { get; init; } = true;
        public string SortBy { get; init; } = "SortName";
        public bool Descending { get; init; }
        public int StartIndex { get; init; }
        public int Limit { get; init; } = 60;
        public string? Filters { get; init; }          // IsPlayed, IsUnplayed, IsFavorite, IsResumable
        public string? Genres { get; init; }           // pipe separated
        public string? SearchTerm { get; init; }
        public string? PersonIds { get; init; }
        public string? Years { get; init; }
        public string Fields { get; init; } = ListFields;
    }

    public Task<ItemsResult> GetItemsAsync(ItemQuery q, CancellationToken ct = default)
    {
        var sb = new StringBuilder("/Items?userId=").Append(UserId);
        if (q.ParentId != null) sb.Append("&parentId=").Append(q.ParentId);
        if (q.IncludeItemTypes != null) sb.Append("&includeItemTypes=").Append(q.IncludeItemTypes);
        sb.Append("&recursive=").Append(q.Recursive ? "true" : "false");
        sb.Append("&sortBy=").Append(q.SortBy).Append("&sortOrder=").Append(q.Descending ? "Descending" : "Ascending");
        sb.Append("&startIndex=").Append(q.StartIndex).Append("&limit=").Append(q.Limit);
        sb.Append("&fields=").Append(q.Fields);
        sb.Append("&enableImageTypes=Primary,Backdrop,Thumb&imageTypeLimit=1&enableTotalRecordCount=true");
        if (q.Filters != null) sb.Append("&filters=").Append(q.Filters);
        if (q.Genres != null) sb.Append("&genres=").Append(Q(q.Genres));
        if (q.Years != null) sb.Append("&years=").Append(q.Years);
        if (q.PersonIds != null) sb.Append("&personIds=").Append(q.PersonIds);
        if (!string.IsNullOrWhiteSpace(q.SearchTerm)) sb.Append("&searchTerm=").Append(Q(q.SearchTerm));
        return GetAsync(sb.ToString(), Json.ItemsResult, ct);
    }

    public Task<ItemsResult> GetGenresAsync(string parentId, CancellationToken ct = default)
        => GetAsync($"/Genres?userId={UserId}&parentId={parentId}&sortBy=SortName", Json.ItemsResult, ct);

    public Task<ItemsResult> GetSeasonsAsync(string seriesId, CancellationToken ct = default)
        => GetAsync($"/Shows/{seriesId}/Seasons?userId={UserId}&fields={ListFields}&enableImages=true", Json.ItemsResult, ct);

    public Task<ItemsResult> GetEpisodesAsync(string seriesId, string? seasonId = null, CancellationToken ct = default)
        => GetAsync($"/Shows/{seriesId}/Episodes?userId={UserId}&fields=Overview,PrimaryImageAspectRatio,MediaSources" + (seasonId != null ? "&seasonId=" + seasonId : ""), Json.ItemsResult, ct);

    public Task<ItemsResult> GetSimilarAsync(string id, int limit = 12, CancellationToken ct = default)
        => GetAsync($"/Items/{id}/Similar?userId={UserId}&limit={limit}&fields={ListFields}", Json.ItemsResult, ct);

    /// <summary>The titles in a collection, in release order (also the order they play in).</summary>
    public async Task<List<BaseItemDto>> GetCollectionItemsAsync(string collectionId, CancellationToken ct = default)
        => (await GetItemsAsync(new ItemQuery { ParentId = collectionId, Recursive = false, SortBy = "PremiereDate,ProductionYear,SortName", Limit = 200 }, ct).ConfigureAwait(false)).Items;

    /// <summary>The collections a title belongs to. Older servers can't tell (no such endpoint): none.</summary>
    public async Task<List<BaseItemDto>> GetCollectionsOfAsync(string itemId, CancellationToken ct = default)
    {
        try { return (await GetAsync($"/Items/{itemId}/Collections?userId={UserId}&fields={ListFields}", Json.ItemsResult, ct).ConfigureAwait(false)).Items; }
        catch (JellyfinException e) when (e.Status == HttpStatusCode.NotFound) { return []; }
    }

    public Task<UserItemDataDto> SetPlayedAsync(string id, bool played, CancellationToken ct = default)
        => SendAsync(Req(played ? HttpMethod.Post : HttpMethod.Delete, $"/UserPlayedItems/{id}?userId={UserId}"), Json.UserItemDataDto, ct);

    public Task<UserItemDataDto> SetFavoriteAsync(string id, bool favorite, CancellationToken ct = default)
        => SendAsync(Req(favorite ? HttpMethod.Post : HttpMethod.Delete, $"/UserFavoriteItems/{id}?userId={UserId}"), Json.UserItemDataDto, ct);

    // ------------------------------------------------------------------ playback

    public Task<PlaybackInfoResponse> GetPlaybackInfoAsync(string itemId, string? mediaSourceId, long startTicks, CancellationToken ct = default)
        => PostAsync($"/Items/{itemId}/PlaybackInfo?userId={UserId}",
            new PlaybackInfoRequest { UserId = UserId, MediaSourceId = mediaSourceId, StartTimeTicks = startTicks, MaxStreamingBitrate = 1_000_000_000 },
            Json.PlaybackInfoRequest, Json.PlaybackInfoResponse, ct);

    /// <summary>Direct (static) stream of the original file. No server-side processing.</summary>
    public string GetDirectStreamUrl(string itemId, MediaSourceInfo source, string? playSessionId)
    {
        var sb = new StringBuilder(Base).Append("/Videos/").Append(itemId).Append("/stream");
        if (!string.IsNullOrEmpty(source.Container) && !source.Container.Contains(',')) sb.Append('.').Append(source.Container);
        sb.Append("?static=true&mediaSourceId=").Append(source.Id).Append("&deviceId=").Append(Q(DeviceId));
        if (playSessionId != null) sb.Append("&playSessionId=").Append(playSessionId);
        if (source.ETag != null) sb.Append("&tag=").Append(source.ETag);
        return sb.ToString();
    }

    /// <summary>Raw external subtitle file. Requesting the file's own format makes the server serve it untouched.</summary>
    public string GetSubtitleUrl(string itemId, string mediaSourceId, MediaStream stream)
    {
        string fmt = Path.GetExtension(stream.Path ?? "").TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(fmt))
            fmt = stream.Codec?.ToLowerInvariant() switch { "subrip" => "srt", "webvtt" => "vtt", null or "" => "srt", var c => c };
        return $"{Base}/Videos/{itemId}/{mediaSourceId}/Subtitles/{stream.Index}/Stream.{fmt}";
    }

    public Task ReportPlaybackStartAsync(PlaybackProgressInfo info, CancellationToken ct = default)
        => PostAsync("/Sessions/Playing", info, Json.PlaybackProgressInfo, ct);

    public Task ReportPlaybackProgressAsync(PlaybackProgressInfo info, CancellationToken ct = default)
        => PostAsync("/Sessions/Playing/Progress", info, Json.PlaybackProgressInfo, ct);

    public Task ReportPlaybackStoppedAsync(PlaybackProgressInfo info, CancellationToken ct = default)
        => PostAsync("/Sessions/Playing/Stopped", info, Json.PlaybackProgressInfo, ct);

    public async Task<List<MediaSegmentDto>> GetMediaSegmentsAsync(string itemId, CancellationToken ct = default)
    {
        try { return (await GetAsync($"/MediaSegments/{itemId}", Json.MediaSegmentsResult, ct).ConfigureAwait(false)).Items; }
        catch (JellyfinException) { return []; }
    }

    public string GetTrickplayTileUrl(string itemId, string mediaSourceId, int width, int index)
        => $"{Base}/Videos/{itemId}/Trickplay/{width}/{index}.jpg?mediaSourceId={mediaSourceId}";

    // ------------------------------------------------------------------ subtitles

    public Task<List<RemoteSubtitleInfo>> SearchRemoteSubtitlesAsync(string itemId, string language3, bool perfectMatch = false, CancellationToken ct = default)
        => GetAsync($"/Items/{itemId}/RemoteSearch/Subtitles/{language3}?isPerfectMatch={(perfectMatch ? "true" : "false")}", Json.ListRemoteSubtitleInfo, ct);

    public Task DownloadRemoteSubtitleAsync(string itemId, string subtitleId, CancellationToken ct = default)
        => SendAsync(Req(HttpMethod.Post, $"/Items/{itemId}/RemoteSearch/Subtitles/{Q(subtitleId)}"), ct);

    /// <summary>
    /// Fetches a remote subtitle's file through the server's providers without saving it.
    /// Unlike the "download" endpoint (which swallows provider errors and only queues an item refresh),
    /// this returns the file right away or fails with a real error.
    /// </summary>
    public async Task<(byte[] data, string? contentType)> GetRemoteSubtitleFileAsync(string subtitleId, CancellationToken ct = default)
    {
        using var res = await _http.SendAsync(Req(HttpMethod.Get, $"/Providers/Subtitles/Subtitles/{Q(subtitleId)}"), ct).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
        var data = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (data.Length == 0) throw new JellyfinException("The server's subtitle provider returned an empty file.");
        return (data, res.Content.Headers.ContentType?.MediaType);
    }

    public Task UploadSubtitleAsync(string itemId, string language3, string format, byte[] data, bool forced = false, bool hearingImpaired = false, CancellationToken ct = default)
        => PostAsync($"/Videos/{itemId}/Subtitles", new UploadSubtitleRequest
        {
            Language = language3,
            Format = format,
            IsForced = forced,
            IsHearingImpaired = hearingImpaired,
            Data = Convert.ToBase64String(data),
        }, Json.UploadSubtitleRequest, ct);

    public Task DeleteSubtitleAsync(string itemId, int index, CancellationToken ct = default)
        => SendAsync(Req(HttpMethod.Delete, $"/Videos/{itemId}/Subtitles/{index}"), ct);

    /// <summary>Downloads an authenticated server resource (e.g. a subtitle file).</summary>
    public async Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", AuthorizationHeader);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
        return await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads a byte range of the original file (used for OpenSubtitles moviehash). Tiny, cheap for the server.</summary>
    public async Task<byte[]> ReadRangeAsync(string url, long from, int length, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", AuthorizationHeader);
        req.Headers.Range = new RangeHeaderValue(from, from + length - 1);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
        return await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ images

    public string ImageUrl(string itemId, string type, string? tag, int maxWidth, int? index = null)
    {
        var sb = new StringBuilder(Base).Append("/Items/").Append(itemId).Append("/Images/").Append(type);
        if (index != null) sb.Append('/').Append(index.Value);
        sb.Append("?maxWidth=").Append(maxWidth.ToString(CultureInfo.InvariantCulture)).Append("&quality=90");
        if (tag != null) sb.Append("&tag=").Append(tag);
        return sb.ToString();
    }

    public string? PrimaryImage(BaseItemDto item, int width)
    {
        if (item.ImageTags?.TryGetValue("Primary", out var tag) == true) return ImageUrl(item.Id, "Primary", tag, width);
        if (item.SeriesPrimaryImageTag != null && item.SeriesId != null) return ImageUrl(item.SeriesId, "Primary", item.SeriesPrimaryImageTag, width);
        if (item.ParentPrimaryImageItemId != null && item.ParentPrimaryImageTag != null) return ImageUrl(item.ParentPrimaryImageItemId, "Primary", item.ParentPrimaryImageTag, width);
        return null;
    }

    /// <summary>Landscape image for an item: episode still, thumb, or backdrop.</summary>
    public string? LandscapeImage(BaseItemDto item, int width, bool preferSeries = false)
    {
        if (!preferSeries && item.IsEpisode && item.ImageTags?.TryGetValue("Primary", out var ep) == true) return ImageUrl(item.Id, "Primary", ep, width);
        if (item.ImageTags?.TryGetValue("Thumb", out var thumb) == true) return ImageUrl(item.Id, "Thumb", thumb, width);
        if (item.ParentThumbItemId != null && item.ParentThumbImageTag != null) return ImageUrl(item.ParentThumbItemId, "Thumb", item.ParentThumbImageTag, width);
        if (item.BackdropImageTags is { Count: > 0 }) return ImageUrl(item.Id, "Backdrop", item.BackdropImageTags[0], width, 0);
        if (item.ParentBackdropItemId != null && item.ParentBackdropImageTags is { Count: > 0 })
            return ImageUrl(item.ParentBackdropItemId, "Backdrop", item.ParentBackdropImageTags[0], width, 0);
        if (item.ImageTags?.TryGetValue("Primary", out var p) == true) return ImageUrl(item.Id, "Primary", p, width);
        return null;
    }

    public string? BackdropImage(BaseItemDto item, int width)
    {
        if (item.BackdropImageTags is { Count: > 0 }) return ImageUrl(item.Id, "Backdrop", item.BackdropImageTags[0], width, 0);
        if (item.ParentBackdropItemId != null && item.ParentBackdropImageTags is { Count: > 0 })
            return ImageUrl(item.ParentBackdropItemId, "Backdrop", item.ParentBackdropImageTags[0], width, 0);
        return null;
    }

    public string? LogoImage(BaseItemDto item, int width)
    {
        if (item.ImageTags?.TryGetValue("Logo", out var tag) == true) return ImageUrl(item.Id, "Logo", tag, width);
        if (item.ParentLogoItemId != null && item.ParentLogoImageTag != null) return ImageUrl(item.ParentLogoItemId, "Logo", item.ParentLogoImageTag, width);
        return null;
    }

    public string? PersonImage(BaseItemPerson p, int width)
        => p.Id != null && p.PrimaryImageTag != null ? ImageUrl(p.Id, "Primary", p.PrimaryImageTag, width) : null;
}
