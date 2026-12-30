using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Winfin.Player.Mpv;

/// <summary>
/// Thin, thread-safe wrapper around a libmpv handle. Property changes are recorded into a
/// lock-free snapshot on mpv's event thread; the UI polls that snapshot at its own pace instead
/// of being flooded with per-frame callbacks.
/// </summary>
public sealed unsafe class MpvPlayer : IDisposable
{
    private nint _ctx;
    private Thread? _eventThread;
    private volatile bool _disposed;
    private readonly Dictionary<ulong, string> _observed = new();
    private ulong _nextObserveId = 1;

    // ---- snapshot (written on event thread, read anywhere) ----
    public double TimePos { get; private set; }
    public double Duration { get; private set; }
    public bool Paused { get; private set; }
    public bool PausedForCache { get; private set; }
    public bool SeekingNow { get; private set; }
    public bool EofReached { get; private set; }
    public bool IdleActive { get; private set; } = true;
    public double Volume { get; private set; } = 100;
    public bool Muted { get; private set; }
    public double Speed { get; private set; } = 1;
    public double CacheBufferingState { get; private set; }
    public double DemuxerCacheTime { get; private set; }
    public double SubDelay { get; private set; }
    public double AudioDelay { get; private set; }
    public string? HwdecCurrent { get; private set; }
    public string? TrackListJson { get; private set; }
    public string? ChapterListJson { get; private set; }
    public string? Aid { get; private set; }
    public string? Sid { get; private set; }
    public string? SecondarySid { get; private set; }

    /// <summary>Incremented whenever track-list / aid / sid / chapters change, so pollers can cheaply detect changes.</summary>
    public int TracksVersion => _tracksVersion;
    private int _tracksVersion;

    public event Action? FileLoaded;
    public event Action<MpvEndFileReason, int>? EndFile;
    public event Action? PlaybackRestart;
    public event Action<string, string>? LogMessage;
    public event Action<string, string?>? PropertyChanged;

    public nint Handle => _ctx;

    public MpvPlayer()
    {
        _ctx = MpvNative.Create();
        if (_ctx == 0) throw new InvalidOperationException("mpv_create failed");
    }

    public void SetOption(string name, string value)
    {
        int r = MpvNative.SetOptionString(_ctx, name, value);
        if (r < 0) Debug.WriteLine($"[mpv] option {name}={value} failed: {MpvNative.Error(r)}");
    }

    public void Initialize()
    {
        Check(MpvNative.Initialize(_ctx), "mpv_initialize");
        MpvNative.RequestLogMessages(_ctx, "warn");

        Observe("time-pos", MpvFormat.Double);
        Observe("duration", MpvFormat.Double);
        Observe("pause", MpvFormat.Flag);
        Observe("paused-for-cache", MpvFormat.Flag);
        Observe("seeking", MpvFormat.Flag);
        Observe("eof-reached", MpvFormat.Flag);
        Observe("idle-active", MpvFormat.Flag);
        Observe("volume", MpvFormat.Double);
        Observe("mute", MpvFormat.Flag);
        Observe("speed", MpvFormat.Double);
        Observe("cache-buffering-state", MpvFormat.Double);
        Observe("demuxer-cache-time", MpvFormat.Double);
        Observe("sub-delay", MpvFormat.Double);
        Observe("audio-delay", MpvFormat.Double);
        Observe("hwdec-current", MpvFormat.String);
        Observe("track-list", MpvFormat.String);
        Observe("chapter-list", MpvFormat.String);
        Observe("aid", MpvFormat.String);
        Observe("sid", MpvFormat.String);
        Observe("secondary-sid", MpvFormat.String);

        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv events", Priority = ThreadPriority.AboveNormal };
        _eventThread.Start();
    }

    private void Observe(string name, MpvFormat format)
    {
        ulong id = _nextObserveId++;
        _observed[id] = name;
        MpvNative.ObserveProperty(_ctx, id, name, format);
    }

    // ---------------- commands ----------------

    public void LoadFile(string url, long startTicks)
    {
        // keep-open can pause the outgoing file right up to replacement. Apply pause=no
        // to the incoming file, along with its start offset, before playback begins.
        var options = "pause=no";
        if (startTicks > 0)
            options += FormattableString.Invariant($",start={startTicks / (double)TimeSpan.TicksPerSecond:0.###}");
        Command("loadfile", url, "replace", "-1", options);
    }

    /// <summary>Runs a command asynchronously (never blocks the caller on mpv's core lock).</summary>
    public void Command(params string[] args) => RunCommand(args, async: true);

    /// <summary>Runs a command synchronously and returns the mpv error code.</summary>
    public int CommandSync(params string[] args) => RunCommand(args, async: false);

    private int RunCommand(string[] args, bool async)
    {
        if (_ctx == 0) return -1;
        var ptrs = stackalloc nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            ptrs[args.Length] = 0;
            int r = async ? MpvNative.CommandAsync(_ctx, 0, ptrs) : MpvNative.Command(_ctx, ptrs);
            if (r < 0) Debug.WriteLine($"[mpv] command {string.Join(' ', args)} failed: {MpvNative.Error(r)}");
            return r;
        }
        finally
        {
            for (int i = 0; i < args.Length; i++) if (ptrs[i] != 0) Marshal.FreeCoTaskMem(ptrs[i]);
        }
    }

    public void SetProperty(string name, string value)
    {
        if (_ctx == 0) return;
        nint s = Marshal.StringToCoTaskMemUTF8(value);
        try { MpvNative.SetPropertyAsync(_ctx, 0, name, MpvFormat.String, &s); }
        finally { Marshal.FreeCoTaskMem(s); }
    }

    public void SetProperty(string name, double value)
    {
        if (_ctx == 0) return;
        MpvNative.SetPropertyAsync(_ctx, 0, name, MpvFormat.Double, &value);
    }

    public void SetProperty(string name, bool value)
    {
        if (_ctx == 0) return;
        int flag = value ? 1 : 0;
        MpvNative.SetPropertyAsync(_ctx, 0, name, MpvFormat.Flag, &flag);
    }

    public void SetPropertySync(string name, string value)
    {
        if (_ctx == 0) return;
        int r = MpvNative.SetPropertyString(_ctx, name, value);
        if (r < 0) Debug.WriteLine($"[mpv] set {name}={value} failed: {MpvNative.Error(r)}");
    }

    public string? GetString(string name)
    {
        if (_ctx == 0) return null;
        nint p = MpvNative.GetPropertyString(_ctx, name);
        if (p == 0) return null;
        try { return MpvNative.PtrToString(p); }
        finally { MpvNative.Free(p); }
    }

    public double? GetDouble(string name)
    {
        if (_ctx == 0) return null;
        double v;
        return MpvNative.GetProperty(_ctx, name, MpvFormat.Double, &v) >= 0 ? v : null;
    }

    // ---------------- event loop ----------------

    private void EventLoop()
    {
        while (!_disposed)
        {
            MpvEvent* ev = MpvNative.WaitEvent(_ctx, -1);
            if (ev == null) continue;
            switch (ev->EventId)
            {
                case MpvEventId.None:
                    continue;
                case MpvEventId.Shutdown:
                    return;
                case MpvEventId.PropertyChange:
                    HandleProperty(ev);
                    break;
                case MpvEventId.FileLoaded:
                    SafeInvoke(() => FileLoaded?.Invoke());
                    break;
                case MpvEventId.EndFile:
                    var ef = (MpvEventEndFile*)ev->Data;
                    var reason = ef->Reason; var err = ef->Error;
                    SafeInvoke(() => EndFile?.Invoke(reason, err));
                    break;
                case MpvEventId.PlaybackRestart:
                    SafeInvoke(() => PlaybackRestart?.Invoke());
                    break;
                case MpvEventId.LogMessage:
                    var lm = (MpvEventLogMessage*)ev->Data;
                    string level = MpvNative.PtrToString(lm->Level) ?? "";
                    string text = (MpvNative.PtrToString(lm->Prefix) ?? "") + ": " + (MpvNative.PtrToString(lm->Text) ?? "").TrimEnd();
                    Debug.WriteLine($"[mpv/{level}] {text}");
                    SafeInvoke(() => LogMessage?.Invoke(level, text));
                    break;
            }
        }
    }

    private void HandleProperty(MpvEvent* ev)
    {
        var prop = (MpvEventProperty*)ev->Data;
        if (!_observed.TryGetValue(ev->ReplyUserdata, out var name)) return;
        bool has = prop->Format != MpvFormat.None && prop->Data != 0;
        double d = has && prop->Format == MpvFormat.Double ? *(double*)prop->Data : 0;
        bool f = has && prop->Format == MpvFormat.Flag && *(int*)prop->Data != 0;
        string? s = has && prop->Format == MpvFormat.String ? MpvNative.PtrToString(*(nint*)prop->Data) : null;

        switch (name)
        {
            case "time-pos": if (has) TimePos = d; break;
            case "duration": Duration = has ? d : 0; break;
            case "pause": Paused = f; break;
            case "paused-for-cache": PausedForCache = f; break;
            case "seeking": SeekingNow = f; break;
            case "eof-reached": EofReached = f; break;
            case "idle-active": IdleActive = f; break;
            case "volume": if (has) Volume = d; break;
            case "mute": Muted = f; break;
            case "speed": if (has) Speed = d; break;
            case "cache-buffering-state": CacheBufferingState = has ? d : 0; break;
            case "demuxer-cache-time": DemuxerCacheTime = has ? d : 0; break;
            case "sub-delay": SubDelay = has ? d : 0; break;
            case "audio-delay": AudioDelay = has ? d : 0; break;
            case "hwdec-current": HwdecCurrent = s; break;
            case "track-list": TrackListJson = s; Interlocked.Increment(ref _tracksVersion); break;
            case "chapter-list": ChapterListJson = s; Interlocked.Increment(ref _tracksVersion); break;
            case "aid": Aid = s; Interlocked.Increment(ref _tracksVersion); break;
            case "sid": Sid = s; Interlocked.Increment(ref _tracksVersion); break;
            case "secondary-sid": SecondarySid = s; Interlocked.Increment(ref _tracksVersion); break;
        }
        if (PropertyChanged != null)
        {
            string? str = s ?? (prop->Format switch
            {
                MpvFormat.Double when has => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
                MpvFormat.Flag when has => f ? "yes" : "no",
                _ => null,
            });
            SafeInvoke(() => PropertyChanged?.Invoke(name, str));
        }
    }

    private static void SafeInvoke(Action a)
    {
        try { a(); } catch (Exception e) { Debug.WriteLine($"[mpv] handler error: {e}"); }
    }

    private static void Check(int r, string what)
    {
        if (r < 0) throw new InvalidOperationException($"{what} failed: {MpvNative.Error(r)}");
    }

    /// <summary>Destroys the core. Any render context must be freed first.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var ctx = _ctx;
        if (ctx == 0) return;
        // Wake the event thread so it observes _disposed and exits before the handle dies.
        MpvNative.Wakeup(ctx);
        if (_eventThread != null && _eventThread != Thread.CurrentThread) _eventThread.Join(3000);
        _ctx = 0;
        MpvNative.TerminateDestroy(ctx);
    }
}
