using System.Text.Json;
using System.Text.Json.Serialization;

namespace Winfin.Jellyfin;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(PublicSystemInfo))]
[JsonSerializable(typeof(AuthenticationResult))]
[JsonSerializable(typeof(UserDto))]
[JsonSerializable(typeof(QuickConnectResult))]
[JsonSerializable(typeof(ItemsResult))]
[JsonSerializable(typeof(BaseItemDto))]
[JsonSerializable(typeof(List<BaseItemDto>))]
[JsonSerializable(typeof(PlaybackInfoResponse))]
[JsonSerializable(typeof(PlaybackInfoRequest))]
[JsonSerializable(typeof(MediaSegmentsResult))]
[JsonSerializable(typeof(List<RemoteSubtitleInfo>))]
[JsonSerializable(typeof(AuthenticateByNameRequest))]
[JsonSerializable(typeof(QuickConnectAuthRequest))]
[JsonSerializable(typeof(UploadSubtitleRequest))]
[JsonSerializable(typeof(PlaybackProgressInfo))]
[JsonSerializable(typeof(ClientCapabilitiesDto))]
[JsonSerializable(typeof(UserItemDataDto))]
[JsonSerializable(typeof(bool))]
internal partial class JellyfinJsonContext : JsonSerializerContext;
