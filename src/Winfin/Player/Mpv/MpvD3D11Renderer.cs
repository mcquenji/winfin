using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Winfin.Player.Mpv;

/// <summary>
/// Renders mpv into a WinUI <see cref="SwapChainPanel"/> using libmpv's Direct3D 11 render API.
/// Decoding (d3d11va) happens on the same device, so frames never leave the GPU.
/// A dedicated thread renders whenever mpv signals a new frame and presents with vsync.
/// </summary>
public sealed unsafe partial class MpvD3D11Renderer : IDisposable
{
    private static readonly Guid IID_ISwapChainPanelNative = new("63aad0b8-7c24-40ff-85a8-640d944cc325");

    private readonly MpvPlayer _mpv;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGISwapChain2? _swapChain;
    private ID3D11Texture2D? _backBuffer;
    private nint _frameLatencyHandle;
    private nint _renderCtx;
    private GCHandle _selfHandle;

    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEvent _stop = new(false);
    private Thread? _thread;

    private readonly Lock _sizeLock = new();
    private int _pendingWidth = 1, _pendingHeight = 1;
    private float _pendingScaleX = 1, _pendingScaleY = 1;
    private bool _resizePending;
    private int _width = 1, _height = 1;
    private const Format SwapFormat = Format.B8G8R8A8_UNorm;
    private const int BufferCount = 2;
    private const SwapChainFlags Flags = SwapChainFlags.FrameLatencyWaitableObject;

    public string? AdapterName { get; private set; }

    public MpvD3D11Renderer(MpvPlayer mpv) => _mpv = mpv;

    /// <summary>Creates the device + swap chain and binds it to the panel. Must run on the UI thread.</summary>
    public void Attach(SwapChainPanel panel)
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        D3D11.D3D11CreateDevice(null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            levels, out _device, out _context).CheckError();

        using (var dxgiDevice = _device!.QueryInterface<IDXGIDevice1>())
        {
            dxgiDevice.MaximumFrameLatency = 1;
            using var adapter = dxgiDevice.GetAdapter();
            AdapterName = adapter.Description.Description;
            using var factory = adapter.GetParent<IDXGIFactory2>();

            _width = Math.Max(1, (int)(panel.ActualWidth * panel.CompositionScaleX));
            _height = Math.Max(1, (int)(panel.ActualHeight * panel.CompositionScaleY));
            var desc = new SwapChainDescription1
            {
                Width = (uint)_width,
                Height = (uint)_height,
                Format = SwapFormat,
                BufferCount = BufferCount,
                BufferUsage = Usage.RenderTargetOutput,
                SampleDescription = new SampleDescription(1, 0),
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipDiscard,
                AlphaMode = AlphaMode.Ignore,
                Flags = Flags,
            };
            using var sc1 = factory.CreateSwapChainForComposition(_device, desc);
            _swapChain = sc1.QueryInterface<IDXGISwapChain2>();
        }
        _swapChain.MaximumFrameLatency = 1;
        _frameLatencyHandle = _swapChain.FrameLatencyWaitableObject;
        _swapChain.MatrixTransform = Matrix3x2.CreateScale(1f / panel.CompositionScaleX, 1f / panel.CompositionScaleY);
        _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);

        SetPanelSwapChain(panel, _swapChain.NativePointer);

        // mpv render context on our device.
        _selfHandle = GCHandle.Alloc(this);
        byte[] apiType = "d3d11\0"u8.ToArray();
        var init = new MpvD3D11InitParams { Device = _device.NativePointer };
        fixed (byte* api = apiType)
        {
            int advanced = 1;
            var p = stackalloc MpvRenderParam[]
            {
                new(MpvRenderParamType.ApiType, (nint)api),
                new(MpvRenderParamType.D3D11InitParams, (nint)(&init)),
                new(MpvRenderParamType.AdvancedControl, (nint)(&advanced)),
                new(MpvRenderParamType.Invalid, 0),
            };
            int r = MpvNative.RenderContextCreate(out _renderCtx, _mpv.Handle, p);
            if (r < 0) throw new InvalidOperationException("mpv_render_context_create(d3d11) failed: " + MpvNative.Error(r));
        }
        MpvNative.RenderContextSetUpdateCallback(_renderCtx, &OnMpvUpdate, GCHandle.ToIntPtr(_selfHandle));

        panel.SizeChanged += (_, _) => QueueResize(panel);
        panel.CompositionScaleChanged += (_, _) => QueueResize(panel);

        _thread = new Thread(RenderLoop) { IsBackground = true, Name = "mpv render", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    private void QueueResize(SwapChainPanel panel)
    {
        lock (_sizeLock)
        {
            _pendingScaleX = panel.CompositionScaleX;
            _pendingScaleY = panel.CompositionScaleY;
            _pendingWidth = Math.Max(1, (int)Math.Round(panel.ActualWidth * _pendingScaleX));
            _pendingHeight = Math.Max(1, (int)Math.Round(panel.ActualHeight * _pendingScaleY));
            _resizePending = true;
        }
        _wake.Set();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnMpvUpdate(nint userdata)
    {
        if (GCHandle.FromIntPtr(userdata).Target is MpvD3D11Renderer r) r._wake.Set();
    }

    private void RenderLoop()
    {
        WaitHandle[] handles = [_wake, _stop];
        bool force = true;
        while (true)
        {
            if (!force && WaitHandle.WaitAny(handles) == 1) break;
            if (_stop.WaitOne(0)) break;

            bool resized = ApplyPendingResize();
            ulong flags = MpvNative.RenderContextUpdate(_renderCtx);
            if ((flags & MpvNative.RenderUpdateFrame) == 0 && !resized && !force) continue;
            force = false;

            if (_frameLatencyHandle != 0) WaitForSingleObjectEx(_frameLatencyHandle, 500, true);

            try
            {
                var fbo = new MpvD3D11Fbo { Texture = _backBuffer!.NativePointer };
                var p = stackalloc MpvRenderParam[]
                {
                    new(MpvRenderParamType.D3D11Fbo, (nint)(&fbo)),
                    new(MpvRenderParamType.Invalid, 0),
                };
                int r = MpvNative.RenderContextRender(_renderCtx, p);
                if (r < 0) Debug.WriteLine("[render] mpv render failed: " + MpvNative.Error(r));
                var hr = _swapChain!.Present(1, PresentFlags.None);
                if (hr.Failure) Debug.WriteLine($"[render] Present failed: {hr}");
                MpvNative.RenderContextReportSwap(_renderCtx);
            }
            catch (Exception e)
            {
                Debug.WriteLine("[render] " + e);
            }
        }
    }

    private bool ApplyPendingResize()
    {
        int w, h; float sx, sy;
        lock (_sizeLock)
        {
            if (!_resizePending) return false;
            _resizePending = false;
            w = _pendingWidth; h = _pendingHeight; sx = _pendingScaleX; sy = _pendingScaleY;
        }
        if (w == _width && h == _height)
        {
            _swapChain!.MatrixTransform = Matrix3x2.CreateScale(1f / sx, 1f / sy);
            return true;
        }
        _backBuffer?.Dispose();
        _backBuffer = null;
        _context!.ClearState();
        _context.Flush();
        var hr = _swapChain!.ResizeBuffers(BufferCount, (uint)w, (uint)h, SwapFormat, Flags);
        if (hr.Failure) Debug.WriteLine($"[render] ResizeBuffers failed: {hr}");
        _width = w; _height = h;
        _swapChain.MatrixTransform = Matrix3x2.CreateScale(1f / sx, 1f / sy);
        _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        return true;
    }

    private static void SetPanelSwapChain(SwapChainPanel panel, nint swapChain)
    {
        nint unk = WinRT.MarshalInspectable<object>.FromManaged(panel);
        try
        {
            Guid iid = IID_ISwapChainPanelNative;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unk, in iid, out nint native));
            try
            {
                var vtbl = *(nint**)native;
                var setSwapChain = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[3];
                Marshal.ThrowExceptionForHR(setSwapChain(native, swapChain));
            }
            finally { Marshal.Release(native); }
        }
        finally { Marshal.Release(unk); }
    }

    /// <summary>Detaches the swap chain from the panel (UI thread) so the panel can be reused.</summary>
    public static void DetachPanel(SwapChainPanel panel)
    {
        try { SetPanelSwapChain(panel, 0); } catch { }
    }

    public void Dispose()
    {
        _stop.Set();
        _thread?.Join(3000);
        if (_renderCtx != 0)
        {
            MpvNative.RenderContextSetUpdateCallback(_renderCtx, null, 0);
            MpvNative.RenderContextFree(_renderCtx);
            _renderCtx = 0;
        }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
        _backBuffer?.Dispose();
        _swapChain?.Dispose();
        _context?.ClearState();
        _context?.Dispose();
        _device?.Dispose();
        _backBuffer = null; _swapChain = null; _context = null; _device = null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObjectEx(nint handle, uint milliseconds, [MarshalAs(UnmanagedType.Bool)] bool alertable);
}
