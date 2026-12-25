using System.Text.Json.Serialization;

namespace Winfin.Jellyfin;

// Hand-written subset of the Jellyfin API models. Enums are kept as strings so the client
// keeps working across server versions that add new values.

public sealed class PublicSystemInfo
{
    public string? ServerName { get; set; }
    public string? Version { get; set; }
    public string? Id { get; set; }
    public string? LocalAddress { get; set; }
}

public sealed class AuthenticationResult
{
    public UserDto? User { get; set; }
    public string? AccessToken { get; set; }
    public string? ServerId { get; set; }
}

public sealed class UserDto
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public string? ServerId { get; set; }
    public string? PrimaryImageTag { get; set; }
    public UserPolicy? Policy { get; set; }
    public UserConfiguration? Configuration { get; set; }
}

public sealed class UserPolicy
{
    public bool IsAdministrator { get; set; }
    public bool EnableSubtitleManagement { get; set; }
    public bool EnableContentDeletion { get; set; }
}

public sealed class UserConfiguration
{
    public string? AudioLanguagePreference { get; set; }
    public string? SubtitleLanguagePreference { get; set; }
    public string? SubtitleMode { get; set; }
    public bool PlayDefaultAudioTrack { get; set; }
}

public sealed class QuickConnectResult
{
    public bool Authenticated { get; set; }
    public string? Secret { get; set; }
    public string? Code { get; set; }
}

public sealed class ItemsResult
{
    public List<BaseItemDto> Items { get; set; } = [];
    public int TotalRecordCount { get; set; }
    public int StartIndex { get; set; }
}

public sealed class UserItemDataDto
{
    public double? PlayedPercentage { get; set; }
    public int? UnplayedItemCount { get; set; }
    public long PlaybackPositionTicks { get; set; }
    public int PlayCount { get; set; }
    public bool IsFavorite { get; set; }
    public bool Played { get; set; }
    public DateTime? LastPlayedDate { get; set; }
}

public sealed class NameIdPair
{
    public string? Name { get; set; }
    public string? Id { get; set; }
}

public sealed class BaseItemPerson
{
    public string? Name { get; set; }
    public string? Id { get; set; }
    public string? Role { get; set; }
    public string? Type { get; set; }
    public string? PrimaryImageTag { get; set; }
}

public sealed class ChapterInfo
{
    public long StartPositionTicks { get; set; }
    public string? Name { get; set; }
    public string? ImageTag { get; set; }
}

public sealed class TrickplayInfo
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int TileWidth { get; set; }
    public int TileHeight { get; set; }
    public int ThumbnailCount { get; set; }
    public int Interval { get; set; }
    public int Bandwidth { get; set; }
}

public sealed class MediaStream
{
    public string? Codec { get; set; }
    public string? Language { get; set; }
    public string? Title { get; set; }
    public string? DisplayTitle { get; set; }
    public string? Type { get; set; }
    public int Index { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsHearingImpaired { get; set; }
    public bool IsExternal { get; set; }
    public bool IsTextSubtitleStream { get; set; }
    public bool SupportsExternalStream { get; set; }
    public string? Path { get; set; }
    public string? DeliveryUrl { get; set; }
    public int? Channels { get; set; }
    public string? ChannelLayout { get; set; }
    public int? BitRate { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? Profile { get; set; }
    public string? VideoRange { get; set; }
    public string? VideoRangeType { get; set; }
    public float? RealFrameRate { get; set; }
    public int? BitDepth { get; set; }
}

public sealed class MediaSourceInfo
{
    public string? Id { get; set; }
    public string? Path { get; set; }
    public string? Protocol { get; set; }
    public string? Container { get; set; }
    public string? Name { get; set; }
    public long? Size { get; set; }
    public long? RunTimeTicks { get; set; }
    public int? Bitrate { get; set; }
    public bool IsRemote { get; set; }
    public bool SupportsDirectPlay { get; set; }
    public bool SupportsDirectStream { get; set; }
    public bool SupportsTranscoding { get; set; }
    public string? TranscodingUrl { get; set; }
    public string? ETag { get; set; }
    public int? DefaultAudioStreamIndex { get; set; }
    public int? DefaultSubtitleStreamIndex { get; set; }
    public List<MediaStream> MediaStreams { get; set; } = [];
}

public sealed class BaseItemDto
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public string? OriginalTitle { get; set; }
    public string? SortName { get; set; }
    public string? ServerId { get; set; }
    public string? Type { get; set; }
    public string? MediaType { get; set; }
    public string? CollectionType { get; set; }
    public bool IsFolder { get; set; }
    public string? Overview { get; set; }
    public List<string>? Taglines { get; set; }
    public List<string>? Genres { get; set; }
    public List<NameIdPair>? Studios { get; set; }
    public List<BaseItemPerson>? People { get; set; }
    public float? CommunityRating { get; set; }
    public float? CriticRating { get; set; }
    public string? OfficialRating { get; set; }
    public int? ProductionYear { get; set; }
    public DateTime? PremiereDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Status { get; set; }
    public long? RunTimeTicks { get; set; }
    public string? Path { get; set; }
    public string? Container { get; set; }
    public string? LocationType { get; set; }

    public string? SeriesId { get; set; }
    public string? SeriesName { get; set; }
    public string? SeasonId { get; set; }
    public string? SeasonName { get; set; }
    public string? ParentId { get; set; }
    public int? IndexNumber { get; set; }
    public int? IndexNumberEnd { get; set; }
    public int? ParentIndexNumber { get; set; }
    public int? ChildCount { get; set; }
    public int? RecursiveItemCount { get; set; }

    public Dictionary<string, string>? ImageTags { get; set; }
    public List<string>? BackdropImageTags { get; set; }
    public string? ParentBackdropItemId { get; set; }
    public List<string>? ParentBackdropImageTags { get; set; }
    public string? SeriesPrimaryImageTag { get; set; }
    public string? ParentThumbItemId { get; set; }
    public string? ParentThumbImageTag { get; set; }
    public string? ParentLogoItemId { get; set; }
    public string? ParentLogoImageTag { get; set; }
    public string? ParentPrimaryImageItemId { get; set; }
    public string? ParentPrimaryImageTag { get; set; }
    public double? PrimaryImageAspectRatio { get; set; }

    public UserItemDataDto? UserData { get; set; }
    public Dictionary<string, string>? ProviderIds { get; set; }
    public List<MediaSourceInfo>? MediaSources { get; set; }
    public List<MediaStream>? MediaStreams { get; set; }
    public List<ChapterInfo>? Chapters { get; set; }
    public Dictionary<string, Dictionary<string, TrickplayInfo>>? Trickplay { get; set; }

    [JsonIgnore] public bool IsEpisode => Type == "Episode";
    [JsonIgnore] public bool IsSeries => Type == "Series";
    [JsonIgnore] public bool IsSeason => Type == "Season";
    [JsonIgnore] public bool IsMovie => Type == "Movie";
    /// <summary>A Jellyfin collection ("box set") of movies and shows.</summary>
    [JsonIgnore] public bool IsCollection => Type == "BoxSet";
    [JsonIgnore] public bool IsPlayable => !IsFolder && MediaType is "Video" or null && Type is not ("Series" or "Season" or "BoxSet" or "Folder" or "CollectionFolder" or "Person");
    [JsonIgnore] public TimeSpan? RunTime => RunTimeTicks is long t ? TimeSpan.FromTicks(t) : null;
    public string? ProviderId(string key) => ProviderIds != null && ProviderIds.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : null;
}

public sealed class PlaybackInfoResponse
{
    public List<MediaSourceInfo> MediaSources { get; set; } = [];
    public string? PlaySessionId { get; set; }
    public string? ErrorCode { get; set; }
}

public sealed class MediaSegmentDto
{
    public string? Id { get; set; }
    public string? ItemId { get; set; }
    public string? Type { get; set; }
    public long StartTicks { get; set; }
    public long EndTicks { get; set; }
}

public sealed class MediaSegmentsResult
{
    public List<MediaSegmentDto> Items { get; set; } = [];
}

public sealed class RemoteSubtitleInfo
{
    public string? ThreeLetterISOLanguageName { get; set; }
    public string? Id { get; set; }
    public string? ProviderName { get; set; }
    public string? Name { get; set; }
    public string? Format { get; set; }
    public string? Author { get; set; }
    public string? Comment { get; set; }
    public DateTime? DateCreated { get; set; }
    public float? CommunityRating { get; set; }
    public float? FrameRate { get; set; }
    public int? DownloadCount { get; set; }
    public bool? IsHashMatch { get; set; }
    public bool? AiTranslated { get; set; }
    public bool? MachineTranslated { get; set; }
    public bool? Forced { get; set; }
    public bool? HearingImpaired { get; set; }
}

// ---- request bodies ----

public sealed class AuthenticateByNameRequest
{
    public string Username { get; set; } = "";
    public string Pw { get; set; } = "";
}

public sealed class QuickConnectAuthRequest
{
    public string Secret { get; set; } = "";
}

public sealed class UploadSubtitleRequest
{
    public string Language { get; set; } = "";
    public string Format { get; set; } = "";
    public bool IsForced { get; set; }
    public bool IsHearingImpaired { get; set; }
    public string Data { get; set; } = "";
}

public sealed class PlaybackInfoRequest
{
    public string? UserId { get; set; }
    public long? MaxStreamingBitrate { get; set; }
    public long? StartTimeTicks { get; set; }
    public string? MediaSourceId { get; set; }
    public bool EnableDirectPlay { get; set; } = true;
    public bool EnableDirectStream { get; set; } = true;
    public bool EnableTranscoding { get; set; }
    public bool AllowVideoStreamCopy { get; set; } = true;
    public bool AllowAudioStreamCopy { get; set; } = true;
    public bool AutoOpenLiveStream { get; set; } = true;
    public DeviceProfile DeviceProfile { get; set; } = DeviceProfile.DirectPlayEverything();
}

public sealed class DeviceProfile
{
    public string Name { get; set; } = "Winfin (mpv)";
    public long MaxStreamingBitrate { get; set; } = 1_000_000_000;
    public long MaxStaticBitrate { get; set; } = 1_000_000_000;
    public List<DirectPlayProfile> DirectPlayProfiles { get; set; } = [];
    public List<object> TranscodingProfiles { get; set; } = [];
    public List<object> ContainerProfiles { get; set; } = [];
    public List<object> CodecProfiles { get; set; } = [];
    public List<SubtitleProfile> SubtitleProfiles { get; set; } = [];

    /// <summary>mpv plays everything, so declare every container/codec as direct-playable and every subtitle as embeddable.
    /// This keeps the server from transcoding or extracting/burning subtitles.</summary>
    public static DeviceProfile DirectPlayEverything()
    {
        var p = new DeviceProfile();
        p.DirectPlayProfiles.Add(new DirectPlayProfile { Type = "Video" });
        p.DirectPlayProfiles.Add(new DirectPlayProfile { Type = "Audio" });
        foreach (var f in new[] { "ass", "ssa", "srt", "subrip", "vtt", "webvtt", "pgs", "pgssub", "dvdsub", "vobsub", "sub", "idx", "dvbsub", "ttml", "mov_text", "sup", "smi", "microdvd" })
        {
            p.SubtitleProfiles.Add(new SubtitleProfile { Format = f, Method = "Embed" });
            p.SubtitleProfiles.Add(new SubtitleProfile { Format = f, Method = "External" });
        }
        return p;
    }
}

public sealed class DirectPlayProfile
{
    public string Type { get; set; } = "Video";
    public string Container { get; set; } = "";
    public string? AudioCodec { get; set; }
    public string? VideoCodec { get; set; }
}

public sealed class SubtitleProfile
{
    public string Format { get; set; } = "";
    public string Method { get; set; } = "Embed";
}

public sealed class PlaybackProgressInfo
{
    public string ItemId { get; set; } = "";
    public string? MediaSourceId { get; set; }
    public string? PlaySessionId { get; set; }
    public long? PositionTicks { get; set; }
    public bool IsPaused { get; set; }
    public bool IsMuted { get; set; }
    public int? VolumeLevel { get; set; }
    public int? AudioStreamIndex { get; set; }
    public int? SubtitleStreamIndex { get; set; }
    public string PlayMethod { get; set; } = "DirectPlay";
    public bool CanSeek { get; set; } = true;
    public float? PlaybackRate { get; set; }
    public string? EventName { get; set; }
}

public sealed class ClientCapabilitiesDto
{
    public List<string> PlayableMediaTypes { get; set; } = ["Video"];
    public List<string> SupportedCommands { get; set; } = [];
    public bool SupportsMediaControl { get; set; }
    public bool SupportsPersistentIdentifier { get; set; } = true;
}
