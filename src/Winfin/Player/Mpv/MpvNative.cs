using System.Runtime.InteropServices;

namespace Winfin.Player.Mpv;

internal enum MpvFormat
{
    None = 0, String = 1, OsdString = 2, Flag = 3, Int64 = 4, Double = 5, Node = 6, NodeArray = 7, NodeMap = 8, ByteArray = 9,
}

internal enum MpvEventId
{
    None = 0, Shutdown = 1, LogMessage = 2, GetPropertyReply = 3, SetPropertyReply = 4, CommandReply = 5,
    StartFile = 6, EndFile = 7, FileLoaded = 8, ClientMessage = 16, VideoReconfig = 17, AudioReconfig = 18,
    Seek = 20, PlaybackRestart = 21, PropertyChange = 22, QueueOverflow = 24, Hook = 25,
}

public enum MpvEndFileReason { Eof = 0, Stop = 2, Quit = 3, Error = 4, Redirect = 5 }

internal enum MpvRenderParamType
{
    Invalid = 0, ApiType = 1, OpenGlInitParams = 2, OpenGlFbo = 3, FlipY = 4, Depth = 5, IccProfile = 6, AmbientLight = 7,
    AdvancedControl = 10, NextFrameInfo = 11, BlockForTargetTime = 12, SkipRendering = 13,
    D3D11InitParams = 21, D3D11Fbo = 22,
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserdata;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventProperty
{
    public nint Name;
    public MpvFormat Format;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventEndFile
{
    public MpvEndFileReason Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventLogMessage
{
    public nint Prefix;
    public nint Level;
    public nint Text;
    public int LogLevel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvRenderParam
{
    public MpvRenderParamType Type;
    public nint Data;
    public MpvRenderParam(MpvRenderParamType type, nint data) { Type = type; Data = data; }
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvD3D11InitParams { public nint Device; }

[StructLayout(LayoutKind.Sequential)]
internal struct MpvD3D11Fbo { public nint Texture; }

internal static unsafe partial class MpvNative
{
    private const string Lib = "libmpv-2.dll";

    [LibraryImport(Lib, EntryPoint = "mpv_client_api_version")] public static partial ulong ClientApiVersion();
    [LibraryImport(Lib, EntryPoint = "mpv_create")] public static partial nint Create();
    [LibraryImport(Lib, EntryPoint = "mpv_initialize")] public static partial int Initialize(nint ctx);
    [LibraryImport(Lib, EntryPoint = "mpv_terminate_destroy")] public static partial void TerminateDestroy(nint ctx);
    [LibraryImport(Lib, EntryPoint = "mpv_error_string")] public static partial nint ErrorString(int error);
    [LibraryImport(Lib, EntryPoint = "mpv_free")] public static partial void Free(nint data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetOptionString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetPropertyString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetProperty(nint ctx, string name, MpvFormat format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property_async", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetPropertyAsync(nint ctx, ulong userdata, string name, MpvFormat format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int GetProperty(nint ctx, string name, MpvFormat format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint GetPropertyString(nint ctx, string name);

    [LibraryImport(Lib, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ObserveProperty(nint ctx, ulong userdata, string name, MpvFormat format);

    [LibraryImport(Lib, EntryPoint = "mpv_command")] public static partial int Command(nint ctx, nint* args);
    [LibraryImport(Lib, EntryPoint = "mpv_command_async")] public static partial int CommandAsync(nint ctx, ulong userdata, nint* args);

    [LibraryImport(Lib, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RequestLogMessages(nint ctx, string minLevel);

    [LibraryImport(Lib, EntryPoint = "mpv_wait_event")] public static partial MpvEvent* WaitEvent(nint ctx, double timeout);
    [LibraryImport(Lib, EntryPoint = "mpv_wakeup")] public static partial void Wakeup(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_create")]
    public static partial int RenderContextCreate(out nint renderCtx, nint ctx, MpvRenderParam* parameters);
    [LibraryImport(Lib, EntryPoint = "mpv_render_context_set_update_callback")]
    public static partial void RenderContextSetUpdateCallback(nint renderCtx, delegate* unmanaged[Cdecl]<nint, void> callback, nint userdata);
    [LibraryImport(Lib, EntryPoint = "mpv_render_context_update")] public static partial ulong RenderContextUpdate(nint renderCtx);
    [LibraryImport(Lib, EntryPoint = "mpv_render_context_render")] public static partial int RenderContextRender(nint renderCtx, MpvRenderParam* parameters);
    [LibraryImport(Lib, EntryPoint = "mpv_render_context_report_swap")] public static partial void RenderContextReportSwap(nint renderCtx);
    [LibraryImport(Lib, EntryPoint = "mpv_render_context_free")] public static partial void RenderContextFree(nint renderCtx);

    public const ulong RenderUpdateFrame = 1;

    public static string? PtrToString(nint p) => p == 0 ? null : Marshal.PtrToStringUTF8(p);
    public static string Error(int code) => PtrToString(ErrorString(code)) ?? code.ToString();
}
