using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace LinkDeck.Core.Helpers.Mirror;

/// <summary>A captured BGRA frame whose backing buffer is returned to the pool on disposal.</summary>
public sealed class CapturedMirrorFrame : IDisposable
{
    private byte[]? _buffer;
    private ID3D11Texture2D? _texture;
    private Action<ID3D11Texture2D>? _returnTexture;

    internal CapturedMirrorFrame(byte[] buffer, int byteCount, int width, int height, long timestampUs, double captureMs)
    {
        _buffer = buffer;
        ByteCount = byteCount;
        Width = width;
        Height = height;
        TimestampUs = timestampUs;
        CaptureMs = captureMs;
    }

    internal CapturedMirrorFrame(ID3D11Texture2D texture, int width, int height, long timestampUs, double captureMs, Action<ID3D11Texture2D> returnTexture)
    {
        _texture = texture;
        _returnTexture = returnTexture;
        Width = width;
        Height = height;
        TimestampUs = timestampUs;
        CaptureMs = captureMs;
    }

    public int Width { get; }
    public int Height { get; }
    public int ByteCount { get; }
    public long TimestampUs { get; }
    public double CaptureMs { get; }
    public ReadOnlyMemory<byte> Pixels => (_buffer ?? throw new ObjectDisposedException(nameof(CapturedMirrorFrame))).AsMemory(0, ByteCount);
    public ID3D11Texture2D Texture => _texture ?? throw new InvalidOperationException("This frame is GPU-backed and has no CPU pixel buffer.");
    public bool IsGpuBacked => _texture is not null;

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer);
        var texture = Interlocked.Exchange(ref _texture, null);
        if (texture is not null)
        {
            var returnTexture = Interlocked.Exchange(ref _returnTexture, null);
            if (returnTexture is null) texture.Dispose();
            else returnTexture(texture);
        }
    }
}

/// <summary>
/// Windows Graphics Capture source. Capture callbacks only publish the newest frame;
/// a slow consumer never builds an unbounded queue or blocks the capture callback.
/// CPU readback is available for diagnostics; GPU-backed frames use a fixed-size texture pool.
/// </summary>
public sealed class WgcMirrorCapture : IAsyncDisposable, IDisposable
{
    private const int FramePoolBufferCount = 3;
    private const int GpuTexturePoolLimit = 3;
    private static readonly Guid CaptureItemInteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid DxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid D3D11Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid GraphicsCaptureSession5Iid = new("67C0EA62-1F85-5061-925A-239BE0AC09CB");

    private readonly object _gate = new();
    private readonly SemaphoreSlim _frameAvailable = new(0, 1);
    private readonly bool _includeCursor;
    private readonly bool _keepGpuTextures;
    private readonly int _adapterIndex;
    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _immediateContext;
    private ID3D11Texture2D? _stagingTexture;
    private readonly Stack<ID3D11Texture2D> _gpuTexturePool = new(GpuTexturePoolLimit);
    private int _gpuTexturesInCirculation;
    private int _gpuTextureWidth;
    private int _gpuTextureHeight;
    private GraphicsCaptureItem? _captureItem;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _captureSession;
    private CapturedMirrorFrame? _latestFrame;
    private bool _started;
    private bool _stopped;
    private long _capturedFrames;
    private long _droppedFrames;
    private long _lastCaptureUs;

    public WgcMirrorCapture(bool includeCursor = true, bool keepGpuTextures = false, int adapterIndex = -1)
    {
        _includeCursor = includeCursor;
        _keepGpuTextures = keepGpuTextures;
        _adapterIndex = adapterIndex;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public string CaptureAdapterName { get; private set; } = "Unknown adapter";
    public bool MinUpdateIntervalConfigured { get; private set; }
    public ID3D11Device D3DDevice => _d3dDevice ?? throw new InvalidOperationException("Capture has not been started.");
    public long CapturedFrames => Interlocked.Read(ref _capturedFrames);
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);
    public long LastCaptureUs => Interlocked.Read(ref _lastCaptureUs);

    public void StartPrimaryDisplay()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopped, this);
            if (_started) throw new InvalidOperationException("Capture is already running.");
            if (!GraphicsCaptureSession.IsSupported())
                throw new PlatformNotSupportedException("Windows Graphics Capture is not supported on this Windows build.");

            if (_adapterIndex < 0)
            {
                _d3dDevice = D3D11.D3D11CreateDevice(
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0]);
            }
            else
            {
                using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                factory.EnumAdapters1(_adapterIndex, out var requestedAdapter).CheckError();
                using (requestedAdapter)
                {
                    D3D11.D3D11CreateDevice(
                        requestedAdapter,
                        DriverType.Unknown,
                        DeviceCreationFlags.BgraSupport,
                        [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
                        out var requestedDevice).CheckError();
                    _d3dDevice = requestedDevice;
                }
            }
            var captureDevice = _d3dDevice ?? throw new InvalidOperationException("D3D11 device creation returned no device.");
            _immediateContext = captureDevice.ImmediateContext;
            using (var multithread = captureDevice.QueryInterface<ID3D11Multithread>())
                multithread.SetMultithreadProtected(true);
            using var dxgiDevice = captureDevice.QueryInterface<IDXGIDevice>();
            dxgiDevice.GetAdapter(out var captureAdapter).CheckError();
            using (captureAdapter)
                CaptureAdapterName = captureAdapter.Description.Description.TrimEnd('\0');
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var winrtDevicePointer));
            try
            {
                var winrtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(winrtDevicePointer);
                var monitor = MonitorFromWindow(GetDesktopWindow(), MonitorDefaultToPrimary);
                _captureItem = CreateCaptureItemForMonitor(monitor);
                Width = _captureItem.Size.Width;
                Height = _captureItem.Size.Height;
                if (Width <= 0 || Height <= 0)
                    throw new InvalidOperationException("Windows returned an invalid display size for screen capture.");

                _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    FramePoolBufferCount,
                    _captureItem.Size);
                _framePool.FrameArrived += OnFrameArrived;
                _captureSession = _framePool.CreateCaptureSession(_captureItem);
                _captureSession.IsCursorCaptureEnabled = _includeCursor;
                if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval"))
                {
                    // Ask WGC for the newest compositor updates; the bounded consumer applies the
                    // negotiated frame cadence and drops stale frames when it cannot keep up.
                    MinUpdateIntervalConfigured = TrySetMinUpdateInterval(_captureSession, TimeSpan.Zero);
                    if (!MinUpdateIntervalConfigured)
                        LinkDeck.Core.Logging.FileLogger.Warning("MirrorCapture", "Windows exposes GraphicsCaptureSession.MinUpdateInterval, but LinkDeck could not request immediate compositor updates; capture cadence may be compositor-limited.");
                    else
                        LinkDeck.Core.Logging.FileLogger.Info("MirrorCapture", "WGC is configured for immediate compositor updates; the bounded consumer controls output cadence.");
                }
                _captureSession.StartCapture();
                _started = true;
            }
            catch
            {
                DisposeNativeResources();
                throw;
            }
            finally
            {
                Marshal.Release(winrtDevicePointer);
            }
        }
    }

    /// <summary>Returns the latest captured frame, replacing any older unread frame.</summary>
    public async ValueTask<CapturedMirrorFrame?> ReadLatestFrameAsync(CancellationToken cancellationToken = default)
    {
        return await Task.Run(() => ReadLatestFrame(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Blocks a dedicated consumer thread until the latest frame is available.</summary>
    public CapturedMirrorFrame? ReadLatestFrame(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            lock (_gate)
            {
                if (_latestFrame is not null)
                {
                    var frame = _latestFrame;
                    _latestFrame = null;
                    _frameAvailable.Wait(0);
                    return frame;
                }
                if (_stopped) return null;
            }
            _frameAvailable.Wait(cancellationToken);
        }
    }

    public ValueTask DisposeAsync()
    {
        Direct3D11CaptureFramePool? framePool;
        GraphicsCaptureSession? captureSession;
        CapturedMirrorFrame? latestFrame;
        ID3D11Texture2D? stagingTexture;
        ID3D11DeviceContext? immediateContext;
        ID3D11Device? d3dDevice;
        List<ID3D11Texture2D> pooledTextures = [];

        lock (_gate)
        {
            if (_stopped) return ValueTask.CompletedTask;
            _stopped = true;
            try { _frameAvailable.Release(); }
            catch (SemaphoreFullException) { }
            framePool = _framePool;
            _framePool = null;
            if (framePool is not null) framePool.FrameArrived -= OnFrameArrived;
            captureSession = _captureSession;
            _captureSession = null;
            _captureItem = null;
            stagingTexture = _stagingTexture;
            _stagingTexture = null;
            immediateContext = _immediateContext;
            _immediateContext = null;
            d3dDevice = _d3dDevice;
            _d3dDevice = null;
            latestFrame = _latestFrame;
            _latestFrame = null;
            while (_gpuTexturePool.TryPop(out var texture))
            {
                pooledTextures.Add(texture);
                _gpuTexturesInCirculation--;
            }
        }

        // Dispose outside the capture lock: FramePool teardown can wait for its callback thread.
        latestFrame?.Dispose();
        captureSession?.Dispose();
        framePool?.Dispose();
        stagingTexture?.Dispose();
        foreach (var texture in pooledTextures) texture.Dispose();
        immediateContext?.Dispose();
        d3dDevice?.Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (_gate)
        {
            if (_stopped || _d3dDevice is null || _immediateContext is null) return;
            CapturedMirrorFrame? frame = null;
            try
            {
                using var captured = sender.TryGetNextFrame();
                var timestampUs = (long)captured.SystemRelativeTime.TotalMicroseconds;
                var startedAt = Stopwatch.GetTimestamp();
                using var source = GetD3DTexture(captured.Surface);
                var description = source.Description;
                if (description.Format != Format.B8G8R8A8_UNorm)
                    throw new NotSupportedException($"WGC returned unsupported pixel format {description.Format}; expected BGRA8.");

                if (_keepGpuTextures)
                {
                    var textureCopy = RentGpuTexture(description.Width, description.Height);
                    if (textureCopy is null)
                    {
                        Interlocked.Increment(ref _droppedFrames);
                        return;
                    }

                    var handedToFrame = false;
                    try
                    {
                        _immediateContext.CopyResource(textureCopy, source);
                        frame = new CapturedMirrorFrame(
                            textureCopy,
                            description.Width,
                            description.Height,
                            timestampUs,
                            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                            ReturnGpuTexture);
                        handedToFrame = true;
                    }
                    finally
                    {
                        if (!handedToFrame) ReturnGpuTexture(textureCopy);
                    }
                }
                else
                {
                    EnsureStagingTexture(description.Width, description.Height);
                    _immediateContext.CopyResource(_stagingTexture!, source);
                    var mapped = _immediateContext.Map(_stagingTexture!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        var byteCount = checked(description.Width * description.Height * 4);
                        var rented = ArrayPool<byte>.Shared.Rent(byteCount);
                        try
                        {
                            var rowBytes = checked(description.Width * 4);
                            for (var row = 0; row < description.Height; row++)
                                Marshal.Copy(IntPtr.Add(mapped.DataPointer, row * mapped.RowPitch), rented, row * rowBytes, rowBytes);

                            frame = new CapturedMirrorFrame(
                                rented,
                                byteCount,
                                description.Width,
                                description.Height,
                                timestampUs,
                                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                        }
                        catch
                        {
                            ArrayPool<byte>.Shared.Return(rented);
                            throw;
                        }
                    }
                    finally
                    {
                        _immediateContext.Unmap(_stagingTexture!, 0);
                    }
                }

                Width = description.Width;
                Height = description.Height;
                Interlocked.Increment(ref _capturedFrames);
                Interlocked.Exchange(ref _lastCaptureUs, frame.TimestampUs);
                if (_latestFrame is not null)
                {
                    _latestFrame.Dispose();
                    Interlocked.Increment(ref _droppedFrames);
                }
                _latestFrame = frame;
                try { _frameAvailable.Release(); }
                catch (SemaphoreFullException) { }
            }
            catch (Exception ex)
            {
                frame?.Dispose();
                LinkDeck.Core.Logging.FileLogger.Warning("MirrorCapture", $"WGC frame capture failed: {ex}");
            }
        }
    }

    private void EnsureStagingTexture(int width, int height)
    {
        var current = _stagingTexture?.Description;
        if (current is not null && current.Value.Width == width && current.Value.Height == height) return;
        _stagingTexture?.Dispose();
        var description = new Texture2DDescription(
            Format.B8G8R8A8_UNorm,
            width,
            height,
            1,
            1,
            BindFlags.None,
            ResourceUsage.Staging,
            CpuAccessFlags.Read,
            1,
            0,
            ResourceOptionFlags.None);
        _stagingTexture = _d3dDevice!.CreateTexture2D(description);
    }

    private ID3D11Texture2D? RentGpuTexture(int width, int height)
    {
        if (_gpuTextureWidth != width || _gpuTextureHeight != height)
        {
            while (_gpuTexturePool.TryPop(out var staleTexture))
            {
                staleTexture.Dispose();
                _gpuTexturesInCirculation--;
            }
            _gpuTextureWidth = width;
            _gpuTextureHeight = height;
        }

        if (_gpuTexturePool.TryPop(out var pooledTexture)) return pooledTexture;
        if (_gpuTexturesInCirculation >= GpuTexturePoolLimit) return null;

        var description = new Texture2DDescription(
            Format.B8G8R8A8_UNorm,
            width,
            height,
            1,
            1,
            BindFlags.ShaderResource,
            ResourceUsage.Default,
            CpuAccessFlags.None,
            1,
            0,
            ResourceOptionFlags.None);
        var texture = _d3dDevice!.CreateTexture2D(description);
        _gpuTexturesInCirculation++;
        return texture;
    }

    private void ReturnGpuTexture(ID3D11Texture2D texture)
    {
        lock (_gate)
        {
            var description = texture.Description;
            if (_stopped || description.Width != _gpuTextureWidth || description.Height != _gpuTextureHeight)
            {
                texture.Dispose();
                _gpuTexturesInCirculation--;
                return;
            }

            _gpuTexturePool.Push(texture);
        }
    }

    private static ID3D11Texture2D GetD3DTexture(IDirect3DSurface surface)
    {
        var surfaceUnknown = WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            var interfaceAccessIid = DxgiInterfaceAccessIid;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfaceUnknown, ref interfaceAccessIid, out var accessPointer));
            try
            {
                var vtable = Marshal.ReadIntPtr(accessPointer);
                var getInterface = Marshal.GetDelegateForFunctionPointer<GetDxgiInterface>(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size));
                var textureId = D3D11Texture2DIid;
                Marshal.ThrowExceptionForHR(getInterface(accessPointer, ref textureId, out var texturePointer));
                return new ID3D11Texture2D(texturePointer);
            }
            finally
            {
                Marshal.Release(accessPointer);
            }
        }
        finally
        {
            WinRT.MarshalInterface<IDirect3DSurface>.DisposeAbi(surfaceUnknown);
        }
    }

    private static bool TrySetMinUpdateInterval(GraphicsCaptureSession session, TimeSpan interval)
    {
        IntPtr sessionPointer = IntPtr.Zero;
        try
        {
            sessionPointer = WinRT.MarshalInspectable<object>.FromManaged(session, unwrapObject: false);
            var iid = GraphicsCaptureSession5Iid;
            var queryResult = Marshal.QueryInterface(sessionPointer, ref iid, out var session6Pointer);
            if (queryResult < 0) return false;

            try
            {
                var vtable = Marshal.ReadIntPtr(session6Pointer);
                var putMinUpdateIntervalPointer = Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size);
                var putMinUpdateInterval = Marshal.GetDelegateForFunctionPointer<PutMinUpdateInterval>(putMinUpdateIntervalPointer);
                return putMinUpdateInterval(session6Pointer, interval.Ticks) >= 0;
            }
            finally
            {
                Marshal.Release(session6Pointer);
            }
        }
        catch (Exception ex)
        {
            LinkDeck.Core.Logging.FileLogger.Warning("MirrorCapture", $"Could not configure the WGC minimum update interval: {ex.Message}");
            return false;
        }
        finally
        {
            if (sessionPointer != IntPtr.Zero)
                WinRT.MarshalInspectable<object>.DisposeAbi(sessionPointer);
        }
    }

    private static GraphicsCaptureItem CreateCaptureItemForMonitor(IntPtr monitor)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, (uint)className.Length, out var hstring));
        try
        {
            var unknownIid = new Guid("00000000-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstring, ref unknownIid, out var factory));
            try
            {
                var interopIid = CaptureItemInteropIid;
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory, ref interopIid, out var interopPointer));
                try
                {
                    var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(interopPointer);
                    var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
                    Marshal.ThrowExceptionForHR(interop.CreateForMonitor(monitor, ref itemIid, out var itemPointer));
                    try
                    {
                        return WinRT.MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPointer);
                    }
                    finally
                    {
                        Marshal.Release(itemPointer);
                    }
                }
                finally
                {
                    Marshal.Release(interopPointer);
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    private void DisposeNativeResources()
    {
        if (_framePool is not null)
        {
            _framePool.FrameArrived -= OnFrameArrived;
            _framePool.Dispose();
            _framePool = null;
        }
        _captureSession?.Dispose();
        _captureSession = null;
        _captureItem = null;
        _stagingTexture?.Dispose();
        _stagingTexture = null;
        _immediateContext?.Dispose();
        _immediateContext = null;
        _d3dDevice?.Dispose();
        _d3dDevice = null;
    }

    private const uint MonitorDefaultToPrimary = 1;

    [DllImport("d3d11.dll", PreserveSig = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, uint length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDxgiInterface(IntPtr self, ref Guid iid, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutMinUpdateInterval(IntPtr self, long durationTicks);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(IntPtr hwnd, ref Guid iid, out IntPtr result);
        [PreserveSig] int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr result);
    }
}
