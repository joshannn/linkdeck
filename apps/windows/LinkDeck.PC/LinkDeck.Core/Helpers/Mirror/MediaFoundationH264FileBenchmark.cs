using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace LinkDeck.Core.Helpers.Mirror;

/// <summary>
/// Runs the Windows-only phase-one capture/encode benchmark. The H.264 file is a
/// diagnostic artifact; the live mirror transport will consume encoded samples in a later phase.
/// </summary>
public static class MediaFoundationH264FileBenchmark
{
    private const int DefaultBitrate = 12_000_000;
    private const long MediaFoundationTicksPerSecond = 10_000_000;
    private const int SinkWriterGetStatisticsVtableIndex = 13;
    private static readonly Guid VideoMajorType = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid D3D11Texture2DInterfaceId = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid CodecApiInterfaceId = new("901DB4C7-31CE-41A2-85DC-8FA0BF41B8DA");
    private static readonly Guid CodecApiLowLatencyMode = new("9C27891A-ED7A-40E1-88E8-B22727A024EE");
    private static readonly Guid MftTransformClsidAttribute = new("6821C42B-65A4-4E82-99BC-9A88205ECD0C");
    private static readonly Guid MftFriendlyNameAttribute = new("314FFBAE-5B41-4C95-9C19-4E7D586FACE3");
    private static readonly Guid MftHardwareUrlAttribute = new("2FB866AC-B078-4942-AB6C-003D05CDA674");

    public static Task<MirrorH264BenchmarkResult> RunAsync(
        string outputPath,
        TimeSpan duration,
        int framesPerSecond = 60,
        bool forceSoftwareEncoder = false,
        bool useGpuInput = false,
        int adapterIndex = -1,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        if (framesPerSecond is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(framesPerSecond));

        return Task.Run(
            () => Run(outputPath, duration, framesPerSecond, forceSoftwareEncoder, useGpuInput, adapterIndex, cancellationToken),
            cancellationToken);
    }

    private static MirrorH264BenchmarkResult Run(
        string outputPath,
        TimeSpan duration,
        int framesPerSecond,
        bool forceSoftwareEncoder,
        bool useGpuInput,
        int adapterIndex,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(outputPath);
        if (File.Exists(fullPath))
            throw new IOException($"Benchmark output already exists: {fullPath}");
        if (!Directory.Exists(Path.GetDirectoryName(fullPath)))
            throw new DirectoryNotFoundException(Path.GetDirectoryName(fullPath));

        MediaFactory.MFStartup(false).CheckError();
        try
        {
            return RunWithMediaFoundation(fullPath, duration, framesPerSecond, forceSoftwareEncoder, useGpuInput, adapterIndex, cancellationToken);
        }
        finally
        {
            MediaFactory.MFShutdown().CheckError();
        }
    }

    private static MirrorH264BenchmarkResult RunWithMediaFoundation(
        string outputPath,
        TimeSpan duration,
        int framesPerSecond,
        bool forceSoftwareEncoder,
        bool useGpuInput,
        int adapterIndex,
        CancellationToken cancellationToken)
    {
        using var capture = new WgcMirrorCapture(keepGpuTextures: useGpuInput, adapterIndex: adapterIndex);
        capture.StartPrimaryDisplay();

        var frameDuration = MediaFoundationTicksPerSecond / framesPerSecond;
        using var d3dManager = useGpuInput ? CreateDeviceManager(capture) : null;
        using var sinkWriterAttributes = MediaFactory.MFCreateAttributes(useGpuInput ? 4u : 3u);
        sinkWriterAttributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, !forceSoftwareEncoder);
        sinkWriterAttributes.Set(SinkWriterAttributeKeys.LowLatency, true);
        sinkWriterAttributes.Set(SinkWriterAttributeKeys.DisableThrottling, true);
        if (d3dManager is not null)
        {
            sinkWriterAttributes.Set(SinkWriterAttributeKeys.D3DManager, d3dManager);
            Console.WriteLine("Sink writer received the capture device through a reset MF DXGI device manager.");
        }

        using var outputType = CreateVideoType(
            VideoFormatGuids.H264,
            capture.Width,
            capture.Height,
            framesPerSecond,
            DefaultBitrate,
            compressed: true);
        using var inputType = CreateVideoType(
            useGpuInput ? VideoFormatGuids.Argb32 : VideoFormatGuids.Rgb32,
            capture.Width,
            capture.Height,
            framesPerSecond,
            bitrate: 0,
            compressed: false,
            defaultStride: useGpuInput ? 0u : unchecked((uint)(-capture.Width * 4)));
        inputType.SetUInt32(
            MediaTypeAttributeKeys.SampleSize,
            checked((uint)(capture.Width * capture.Height * 4))).CheckError();

        using var writer = MediaFactory.MFCreateSinkWriterFromURL(outputPath, null, sinkWriterAttributes);
        var streamIndex = writer.AddStream(outputType);
        writer.SetInputMediaType(streamIndex, inputType, null);
        writer.BeginWriting();
        using var writerEx = writer.QueryInterface<IMFSinkWriterEx>();

        var captureTimings = new List<double>();
        var samplePreparationTimings = new List<double>();
        var submissionTimings = new List<double>();
        var statisticsQueryTimings = new List<double>();
        var frameProcessingTimings = new List<double>();
        var encoderInputToOutputTimings = new List<double>();
        var captureToEncoderOutputTimings = new List<double>();
        var submittedCaptureTimestampsUs = new List<long>();
        var submittedQpcTimestamps = new List<long>();
        var framesRead = 0L;
        var framesSubmitted = 0L;
        var paceDrops = 0L;
        ulong lastEncodedSampleCount = 0;
        var runTimer = Stopwatch.StartNew();
        string? encoderName = null;
        string? encoderClsid = null;
        var hardwareEncoderDetected = false;
        InspectEncoderTransform(
            writerEx,
            streamIndex,
            ref encoderName,
            ref encoderClsid,
            ref hardwareEncoderDetected);

        while (runTimer.Elapsed < duration)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var frame = capture.ReadLatestFrame(cancellationToken);
            if (frame is null) break;
            var frameProcessingStarted = Stopwatch.GetTimestamp();
            framesRead++;
            captureTimings.Add(frame.CaptureMs);

            var scheduledFrame = framesSubmitted;
            var sendDueTicks = (long)(scheduledFrame * (Stopwatch.Frequency / (double)framesPerSecond));
            if (runTimer.ElapsedTicks < sendDueTicks)
            {
                paceDrops++;
                continue;
            }

            var preparationStarted = Stopwatch.GetTimestamp();
            using var sample = MediaFactory.MFCreateSample();
            if (frame.IsGpuBacked)
            {
                using var surfaceBuffer = MediaFactory.MFCreateDXGISurfaceBuffer(
                    D3D11Texture2DInterfaceId,
                    frame.Texture,
                    0,
                    false);
                using var surfaceBuffer2D = surfaceBuffer.QueryInterface<IMF2DBuffer>();
                // DXGI buffers are created with a zero current length. The sink writer rejects
                // them with E_INVALIDARG until the visible contiguous surface length is set.
                surfaceBuffer.CurrentLength = surfaceBuffer2D.ContiguousLength;
                sample.AddBuffer(surfaceBuffer);
            }
            else
            {
                var inputBytes = frame.Pixels;
                if (!MemoryMarshal.TryGetArray(inputBytes, out var segment) || segment.Array is null)
                    throw new InvalidOperationException("The capture frame is not backed by a reusable pixel buffer.");

                using var mediaBuffer = MediaFactory.MFCreateMemoryBuffer(frame.ByteCount);
                mediaBuffer.Lock(out var destination, out _, out _);
                try
                {
                    Marshal.Copy(segment.Array, segment.Offset, destination, frame.ByteCount);
                    mediaBuffer.CurrentLength = frame.ByteCount;
                }
                finally
                {
                    mediaBuffer.Unlock();
                }
                sample.AddBuffer(mediaBuffer);
            }
            sample.SampleTime = framesSubmitted * frameDuration;
            sample.SampleDuration = frameDuration;
            samplePreparationTimings.Add(Stopwatch.GetElapsedTime(preparationStarted).TotalMilliseconds);

            var submitStarted = Stopwatch.GetTimestamp();
            writer.WriteSample(streamIndex, sample);
            submissionTimings.Add(Stopwatch.GetElapsedTime(submitStarted).TotalMilliseconds);
            submittedCaptureTimestampsUs.Add(frame.TimestampUs);
            submittedQpcTimestamps.Add(submitStarted);
            framesSubmitted++;

            var statisticsStarted = Stopwatch.GetTimestamp();
            var writerStatistics = ReadSinkWriterStatistics(writer, streamIndex);
            statisticsQueryTimings.Add(Stopwatch.GetElapsedTime(statisticsStarted).TotalMilliseconds);
            frameProcessingTimings.Add(Stopwatch.GetElapsedTime(frameProcessingStarted).TotalMilliseconds);
            if (writerStatistics.NumSamplesEncoded > lastEncodedSampleCount)
            {
                lastEncodedSampleCount = writerStatistics.NumSamplesEncoded;
                var encodedSampleIndex = writerStatistics.LlLastTimestampEncoded / frameDuration;
                if (encodedSampleIndex >= 0 && encodedSampleIndex < submittedCaptureTimestampsUs.Count)
                {
                    var encodedInputQpc = submittedQpcTimestamps[checked((int)encodedSampleIndex)];
                    var inputToOutputMs = Stopwatch.GetElapsedTime(encodedInputQpc).TotalMilliseconds;
                    if (inputToOutputMs >= 0 && inputToOutputMs < 1_000)
                        encoderInputToOutputTimings.Add(inputToOutputMs);

                    var encodedCaptureTimestampUs = submittedCaptureTimestampsUs[checked((int)encodedSampleIndex)];
                    var nowQpcTimestampUs = Stopwatch.GetTimestamp() * 1_000_000d / Stopwatch.Frequency;
                    var captureToOutputMs = (nowQpcTimestampUs - encodedCaptureTimestampUs) / 1_000d;
                    if (captureToOutputMs >= 0 && captureToOutputMs < 1_000)
                        captureToEncoderOutputTimings.Add(captureToOutputMs);
                }
            }

        }

        runTimer.Stop();
        writer.Finalize();

        return new MirrorH264BenchmarkResult(
            outputPath,
            capture.Width,
            capture.Height,
            framesPerSecond,
            framesRead,
            framesSubmitted,
            capture.CapturedFrames,
            capture.DroppedFrames,
            paceDrops,
            runTimer.Elapsed,
            Mean(captureTimings),
            Percentile95(captureTimings),
            Mean(samplePreparationTimings),
            Percentile95(samplePreparationTimings),
            Mean(submissionTimings),
            Percentile95(submissionTimings),
            Mean(statisticsQueryTimings),
            Percentile95(statisticsQueryTimings),
            Mean(frameProcessingTimings),
            Percentile95(frameProcessingTimings),
            encoderInputToOutputTimings.Count,
            Mean(encoderInputToOutputTimings),
            Percentile95(encoderInputToOutputTimings),
            useGpuInput,
            capture.CaptureAdapterName,
            captureToEncoderOutputTimings.Count,
            Mean(captureToEncoderOutputTimings),
            Percentile95(captureToEncoderOutputTimings),
            forceSoftwareEncoder,
            hardwareEncoderDetected,
            encoderName,
            encoderClsid,
            new FileInfo(outputPath).Length);
    }

    private static void InspectEncoderTransform(
        IMFSinkWriterEx writer,
        int streamIndex,
        ref string? encoderName,
        ref string? encoderClsid,
        ref bool hardwareEncoderDetected)
    {
        for (var transformIndex = 0; transformIndex < 8; transformIndex++)
        {
            try
            {
                writer.GetTransformForStream(streamIndex, transformIndex, out var category, out var transform);
                using (transform)
                using (var attributes = transform.Attributes)
                {
                    Guid transformClsid;
                    try { transformClsid = attributes.Get<Guid>(MftTransformClsidAttribute); }
                    catch { transformClsid = Guid.Empty; }
                    var transformLabel = transformClsid == Guid.Empty
                        ? $"category {category:D}, CLSID unavailable"
                        : $"CLSID {transformClsid:D}";

                    try
                    {
                        attributes.SetUInt32(SinkWriterAttributeKeys.LowLatency, 1).CheckError();
                        Console.WriteLine($"Transform {transformLabel}: MF_LOW_LATENCY={attributes.GetUInt32(SinkWriterAttributeKeys.LowLatency)}.");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Transform {transformLabel}: could not set/read MF_LOW_LATENCY ({ex.Message}).");
                    }

                    TrySetCodecApiLowLatency(transform.NativePointer, transformLabel);

                    var name = TryReadString(attributes, MftFriendlyNameAttribute);
                    var hardwareUrl = TryReadString(attributes, MftHardwareUrlAttribute);
                    Console.WriteLine($"Transform details: {transformLabel}; name='{name ?? "not exposed"}'; hardware URL present={!string.IsNullOrWhiteSpace(hardwareUrl)}.");
                    if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(hardwareUrl))
                    {
                        encoderName = name;
                        encoderClsid = transformClsid == Guid.Empty ? null : transformClsid.ToString("D");
                        hardwareEncoderDetected |= !string.IsNullOrWhiteSpace(hardwareUrl);
                    }
                }
            }
            catch
            {
                return;
            }
        }
    }

    private static IMFDXGIDeviceManager CreateDeviceManager(WgcMirrorCapture capture)
    {
        Marshal.ThrowExceptionForHR(MFCreateDXGIDeviceManager(out var resetToken, out var deviceManagerPointer));
        var deviceManager = new IMFDXGIDeviceManager(deviceManagerPointer);
        try
        {
            var vtable = Marshal.ReadIntPtr(deviceManager.NativePointer);
            var resetDevicePointer = Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size);
            var resetDevice = Marshal.GetDelegateForFunctionPointer<ResetD3DDevice>(resetDevicePointer);
            Marshal.ThrowExceptionForHR(resetDevice(deviceManager.NativePointer, capture.D3DDevice.NativePointer, resetToken));
            return deviceManager;
        }
        catch
        {
            deviceManager.Dispose();
            throw;
        }
    }

    private static void TrySetCodecApiLowLatency(IntPtr transformPointer, string transformLabel)
    {
        IntPtr codecApiPointer = IntPtr.Zero;
        IntPtr variantPointer = IntPtr.Zero;
        try
        {
            var codecApiId = CodecApiInterfaceId;
            var queryHr = Marshal.QueryInterface(transformPointer, ref codecApiId, out codecApiPointer);
            if (queryHr < 0)
            {
                Console.WriteLine($"Transform {transformLabel}: ICodecAPI unavailable, HRESULT=0x{queryHr:X8}.");
                return;
            }

            variantPointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<NativeVariant>());
            Marshal.StructureToPtr(new NativeVariant { Type = 11, BooleanValue = -1 }, variantPointer, false);

            var vtable = Marshal.ReadIntPtr(codecApiPointer);
            var setValuePointer = Marshal.ReadIntPtr(vtable, 9 * IntPtr.Size);
            var setValue = Marshal.GetDelegateForFunctionPointer<CodecApiSetValue>(setValuePointer);
            var propertyId = CodecApiLowLatencyMode;
            var setHr = setValue(codecApiPointer, ref propertyId, variantPointer);
            Console.WriteLine($"Transform {transformLabel}: CODECAPI_AVLowLatencyMode=TRUE, HRESULT=0x{setHr:X8}.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Transform {transformLabel}: ICodecAPI low-latency update failed ({ex.Message}).");
        }
        finally
        {
            if (variantPointer != IntPtr.Zero) Marshal.FreeCoTaskMem(variantPointer);
            if (codecApiPointer != IntPtr.Zero) Marshal.Release(codecApiPointer);
        }
    }

    private static IMFMediaType CreateVideoType(
        Guid subtype,
        int width,
        int height,
        int framesPerSecond,
        uint bitrate,
        bool compressed,
        uint defaultStride = 0)
    {
        var mediaType = MediaFactory.MFCreateMediaType();
        try
        {
            mediaType.Set(MediaTypeAttributeKeys.MajorType, VideoMajorType);
            mediaType.Set(MediaTypeAttributeKeys.Subtype, subtype);
            mediaType.SetUInt64(MediaTypeAttributeKeys.FrameSize, PackPair(width, height)).CheckError();
            mediaType.SetUInt64(MediaTypeAttributeKeys.FrameRate, PackPair(framesPerSecond, 1)).CheckError();
            mediaType.SetUInt64(MediaTypeAttributeKeys.PixelAspectRatio, PackPair(1, 1)).CheckError();
            mediaType.SetUInt32(
                MediaTypeAttributeKeys.InterlaceMode,
                (uint)VideoInterlaceMode.Progressive).CheckError();
            mediaType.Set(MediaTypeAttributeKeys.Compressed, compressed);
            mediaType.Set(MediaTypeAttributeKeys.FixedSizeSamples, true);
            mediaType.Set(MediaTypeAttributeKeys.AllSamplesIndependent, true);

            if (defaultStride != 0)
                mediaType.SetUInt32(MediaTypeAttributeKeys.DefaultStride, defaultStride).CheckError();
            if (bitrate != 0)
                mediaType.SetUInt32(MediaTypeAttributeKeys.AvgBitrate, bitrate).CheckError();

            return mediaType;
        }
        catch
        {
            mediaType.Dispose();
            throw;
        }
    }

    private static string? TryReadString(IMFAttributes attributes, Guid key)
    {
        try { return attributes.GetString(key); }
        catch { return null; }
    }

    private static SinkWriterStatistics ReadSinkWriterStatistics(IMFSinkWriter writer, int streamIndex)
    {
        // The generated Vortice convenience method leaves MF_SINK_WRITER_STATISTICS.cb unset.
        // Call the native vtable entry with the required structure size instead.
        var vtable = Marshal.ReadIntPtr(writer.NativePointer);
        var methodPointer = Marshal.ReadIntPtr(vtable, SinkWriterGetStatisticsVtableIndex * IntPtr.Size);
        var getStatistics = Marshal.GetDelegateForFunctionPointer<GetSinkWriterStatistics>(methodPointer);
        var statistics = new SinkWriterStatistics { Cb = Marshal.SizeOf<SinkWriterStatistics>() };
        Marshal.ThrowExceptionForHR(getStatistics(writer.NativePointer, checked((uint)streamIndex), ref statistics));
        return statistics;
    }

    private static ulong PackPair(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    private static double Mean(IReadOnlyCollection<double> values) =>
        values.Count == 0 ? 0 : values.Average();

    private static double Percentile95(IReadOnlyCollection<double> values) =>
        values.Count == 0 ? 0 : values.Order().Skip((int)(values.Count * 0.95)).First();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSinkWriterStatistics(IntPtr self, uint streamIndex, ref SinkWriterStatistics statistics);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ResetD3DDevice(IntPtr self, IntPtr d3dDevice, int resetToken);

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct NativeVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public short BooleanValue;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CodecApiSetValue(IntPtr self, ref Guid propertyId, IntPtr variantPointer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateDXGIDeviceManager(out int resetToken, out IntPtr deviceManager);

}

public sealed record MirrorH264BenchmarkResult(
    string OutputPath,
    int Width,
    int Height,
    int TargetFramesPerSecond,
    long FramesRead,
    long FramesSubmitted,
    long CaptureEvents,
    long CapturePoolDrops,
    long PacingDrops,
    TimeSpan Duration,
    double CaptureCopyMeanMs,
    double CaptureCopyP95Ms,
    double SamplePreparationMeanMs,
    double SamplePreparationP95Ms,
    double SinkWriterSubmissionMeanMs,
    double SinkWriterSubmissionP95Ms,
    double SinkWriterStatisticsMeanMs,
    double SinkWriterStatisticsP95Ms,
    double PerFrameProcessingMeanMs,
    double PerFrameProcessingP95Ms,
    long EncoderInputToOutputSamplesObserved,
    double EncoderInputToOutputMeanMs,
    double EncoderInputToOutputP95Ms,
    bool GpuNativeInputUsed,
    string CaptureAdapterName,
    long EncoderOutputSamplesObserved,
    double CaptureToEncoderOutputMeanMs,
    double CaptureToEncoderOutputP95Ms,
    bool SoftwareEncoderForced,
    bool HardwareEncoderDetected,
    string? EncoderName,
    string? EncoderClsid,
    long FileSizeBytes);
