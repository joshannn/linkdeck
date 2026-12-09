using System.Drawing;
using System.Windows.Forms;
using LinkDeck.Core.Helpers.Mirror;

var options = BenchmarkOptions.Parse(args);
using var pattern = options.ShowPattern ? new BenchmarkPatternWindow() : null;

MirrorH264BenchmarkResult result;
try
{
    result = await MediaFoundationH264FileBenchmark.RunAsync(
        options.OutputPath,
        TimeSpan.FromSeconds(options.DurationSeconds),
        framesPerSecond: options.FramesPerSecond,
        forceSoftwareEncoder: options.ForceSoftware,
        useGpuInput: options.UseGpuInput,
        adapterIndex: options.AdapterIndex);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Benchmark failed: {ex.GetType().Name}: {ex.Message}");
    return 1;
}

Console.WriteLine($"Output: {result.OutputPath}");
Console.WriteLine($"Capture: {result.Width}x{result.Height} at {result.TargetFramesPerSecond} FPS for {result.Duration.TotalSeconds:F2}s");
Console.WriteLine($"Capture callbacks: {result.CaptureEvents} ({result.CaptureEvents / result.Duration.TotalSeconds:F1} FPS)");
Console.WriteLine($"Frames read/submitted: {result.FramesRead}/{result.FramesSubmitted}; pacing drops: {result.PacingDrops}; capture-pool drops: {result.CapturePoolDrops}");
Console.WriteLine($"Capture copy: mean {result.CaptureCopyMeanMs:F2} ms, p95 {result.CaptureCopyP95Ms:F2} ms");
Console.WriteLine($"Sample preparation / CPU upload: mean {result.SamplePreparationMeanMs:F2} ms, p95 {result.SamplePreparationP95Ms:F2} ms");
Console.WriteLine($"Sink-writer submission: mean {result.SinkWriterSubmissionMeanMs:F2} ms, p95 {result.SinkWriterSubmissionP95Ms:F2} ms");
Console.WriteLine($"Sink-writer statistics poll: mean {result.SinkWriterStatisticsMeanMs:F2} ms, p95 {result.SinkWriterStatisticsP95Ms:F2} ms");
Console.WriteLine($"Per-frame benchmark processing: mean {result.PerFrameProcessingMeanMs:F2} ms, p95 {result.PerFrameProcessingP95Ms:F2} ms");
Console.WriteLine($"Encoder input-to-output completion: {result.EncoderInputToOutputSamplesObserved} samples; mean {result.EncoderInputToOutputMeanMs:F2} ms, p95 {result.EncoderInputToOutputP95Ms:F2} ms");
Console.WriteLine($"Input surface path: {(result.GpuNativeInputUsed ? "GPU DXGI surface" : "CPU staging/readback")}");
Console.WriteLine($"Capture adapter: {result.CaptureAdapterName}");
Console.WriteLine($"Capture-to-encoder-output observed: {result.EncoderOutputSamplesObserved} samples; mean {result.CaptureToEncoderOutputMeanMs:F2} ms, p95 {result.CaptureToEncoderOutputP95Ms:F2} ms");
Console.WriteLine($"Encoder: {(result.HardwareEncoderDetected ? "hardware MFT" : "hardware MFT not detected")}; software forced: {result.SoftwareEncoderForced}; name: {result.EncoderName ?? "not exposed by this MFT"}; CLSID: {result.EncoderClsid ?? "unknown"}");
Console.WriteLine($"File size: {result.FileSizeBytes:N0} bytes");
Console.WriteLine("Note: input-to-output timing starts at WriteSample entry and ends when sink-writer statistics report that sample encoded; it includes sink-writer/MFT queueing. Capture-to-output also includes WGC delivery and any CPU readback.");

sealed record BenchmarkOptions(string OutputPath, int DurationSeconds, int FramesPerSecond, bool ForceSoftware, bool UseGpuInput, bool ShowPattern, int AdapterIndex)
{
    public static BenchmarkOptions Parse(string[] args)
    {
        string? output = null;
        var duration = 5;
        var fps = 60;
        var forceSoftware = false;
        var useGpuInput = false;
        var showPattern = false;
        var adapterIndex = -1;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--output" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--seconds" when i + 1 < args.Length:
                    duration = int.Parse(args[++i]);
                    break;
                case "--fps" when i + 1 < args.Length:
                    fps = int.Parse(args[++i]);
                    break;
                case "--adapter-index" when i + 1 < args.Length:
                    adapterIndex = int.Parse(args[++i]);
                    if (adapterIndex < 0) throw new ArgumentOutOfRangeException(nameof(adapterIndex), "Adapter index must be non-negative.");
                    break;
                case "--software":
                    forceSoftware = true;
                    break;
                case "--gpu-input":
                    useGpuInput = true;
                    break;
                case "--pattern":
                    showPattern = true;
                    break;
                case "--help":
                    PrintHelp();
                    Environment.Exit(0);
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
            }
        }

        output ??= Path.Combine(Path.GetTempPath(), $"LinkDeck-Mirror-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
        if (duration < 1) throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be at least one second.");
        return new BenchmarkOptions(output, duration, fps, forceSoftware, useGpuInput, showPattern, adapterIndex);
    }

    private static void PrintHelp()
    {
        Console.WriteLine("LinkDeck.MirrorBenchmark [--output <file.mp4>] [--seconds <n>] [--fps <n>] [--software] [--gpu-input] [--adapter-index <n>] [--pattern]");
        Console.WriteLine("--pattern displays a small moving window so capture cadence can be measured on a static desktop.");
        Console.WriteLine("--gpu-input keeps the captured DXGI texture on the GPU and gives the sink writer the reset capture device manager.");
        Console.WriteLine("--adapter-index selects a DXGI adapter (default: D3D11 hardware default); use the printed Capture adapter to verify the selected GPU.");
    }
}

sealed class BenchmarkPatternWindow : IDisposable
{
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Thread _thread;
    private PatternForm? _form;

    public BenchmarkPatternWindow()
    {
        _thread = new Thread(() =>
        {
            _form = new PatternForm(_ready);
            Application.Run(_form);
        }) { IsBackground = true, Name = "LinkDeck benchmark pattern" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        if (_form is not null && !_form.IsDisposed)
            _form.BeginInvoke(new Action(_form.Close));
        _thread.Join(TimeSpan.FromSeconds(3));
        _ready.Dispose();
    }

    private sealed class PatternForm : Form
    {
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1 };
        private int _tick;

        public PatternForm(ManualResetEventSlim ready)
        {
            ClientSize = new Size(400, 240);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(Screen.PrimaryScreen!.Bounds.Right - 410, Screen.PrimaryScreen.Bounds.Bottom - 280);
            ShowInTaskbar = false;
            TopMost = true;
            Text = "LinkDeck mirror benchmark pattern";
            _timer.Tick += (_, _) => { _tick++; Invalidate(); };
            Shown += (_, _) => { Activate(); ready.Set(); _timer.Start(); };
            FormClosed += (_, _) => _timer.Stop();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.FromArgb(18 + _tick % 180, 35 + _tick * 3 % 180, 60 + _tick * 5 % 180));
            using var brush = new SolidBrush(Color.FromArgb(255, 240 - _tick % 160, 30 + _tick * 7 % 200));
            e.Graphics.FillEllipse(brush, _tick * 7 % Math.Max(1, ClientSize.Width - 60), 65, 55, 55);
            e.Graphics.DrawString($"LinkDeck { _tick }", Font, Brushes.White, 12, 12);
            base.OnPaint(e);
        }
    }
}
