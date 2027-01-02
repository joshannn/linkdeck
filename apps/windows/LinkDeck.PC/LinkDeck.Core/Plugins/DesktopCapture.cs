using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace LinkDeck.Core.Plugins;

// Keep in sync with Android MirrorPacing. Debounce isolated spikes and recover slowly.
internal sealed class MirrorPacing
{
    public int Quality { get; private set; } = 58;
    private int _pressure, _stable;

    public int AfterFrame(long workMs, int bytes)
    {
        if (workMs >= 20 || bytes > 140 * 1024 || bytes <= 0)
        {
            _stable = 0;
            if (++_pressure >= 3)
            {
                Quality = Math.Max(40, Quality - 6);
                _pressure = 0;
            }
        }
        else
        {
            _pressure = Math.Max(0, _pressure - 1);
            if (workMs <= 15 && bytes <= 100 * 1024)
            {
                if (++_stable >= 45)
                {
                    Quality = Math.Min(58, Quality + 3);
                    _stable = 0;
                }
            }
            else _stable = 0;
        }
        return (int)Math.Clamp(16L - workMs, 0, 16);
    }
}

// Keep the receiver's read timeout alive on an idle desktop. The encoder's memory
// is reused on the next capture, so retain an independent copy of the last payload.
internal sealed class DesktopChanges
{
    private byte[] _previous = [];
    private int _length;
    private long _sentAt;

    public bool ShouldSend(ReadOnlySpan<byte> jpeg, long now)
    {
        if (now - _sentAt < 1000 && jpeg.SequenceEqual(_previous.AsSpan(0, _length))) return false;
        if (_previous.Length < jpeg.Length) _previous = new byte[Math.Max(jpeg.Length, 192 * 1024)];
        jpeg.CopyTo(_previous);
        _length = jpeg.Length;
        _sentAt = now;
        return true;
    }
}

// One set of GDI surfaces per share. A slow write naturally limits the capture loop.
internal sealed class DesktopCapture : IDisposable
{
    private readonly ImageCodecInfo _encoder = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
    private readonly MemoryStream _output = new(192 * 1024);
    private Bitmap? _capture, _scaled;
    private Graphics? _desktop, _target;

    internal static Size FrameSize(Size source)
    {
        double ratio = Math.Min(1, 1280d / Math.Max(source.Width, source.Height));
        return new Size(Math.Max(1, (int)(source.Width * ratio)), Math.Max(1, (int)(source.Height * ratio)));
    }

    // The sender awaits each write before Next reuses this stream.
    public (ReadOnlyMemory<byte> Jpeg, int Width, int Height, int SourceWidth, int SourceHeight)? Next(int initialQuality)
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? throw new InvalidOperationException("No active display");
        if (_capture?.Size != bounds.Size)
        {
            ReleaseSurfaces();
            var size = FrameSize(bounds.Size);
            _capture = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
            _desktop = Graphics.FromImage(_capture);
            _scaled = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
            _target = Graphics.FromImage(_scaled);
            _target.CompositingMode = CompositingMode.SourceCopy;
            _target.InterpolationMode = InterpolationMode.Bilinear;
        }
        _desktop!.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        _target!.DrawImage(_capture, new Rectangle(Point.Empty, _scaled!.Size), 0, 0, bounds.Width, bounds.Height, GraphicsUnit.Pixel);
        for (long quality = initialQuality; ; quality = Math.Max(40, quality - 6))
        {
            _output.SetLength(0);
            using var options = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, quality) } };
            _scaled.Save(_output, _encoder, options);
            if (_output.Length <= 512 * 1024)
                return (_output.GetBuffer().AsMemory(0, (int)_output.Length), _scaled.Width, _scaled.Height, bounds.Width, bounds.Height);
            if (quality == 40) return null;
        }
    }

    private void ReleaseSurfaces()
    {
        _desktop?.Dispose();
        _target?.Dispose();
        _capture?.Dispose();
        _scaled?.Dispose();
    }

    public void Dispose()
    {
        ReleaseSurfaces();
        _output.Dispose();
    }
}
