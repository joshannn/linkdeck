using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using LinkDeck.Core.Protocol;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LinkDeck.Core.Plugins;

public sealed record ScreenAudioOffer(int Port, string Ticket)
{
    internal static ScreenAudioOffer? Parse(int videoPort, int port, string ticket) =>
        port is >= 17251 and <= 17260 && port != videoPort &&
        ticket.Length == 32 && ticket.All(Uri.IsHexDigit) ? new(port, ticket) : null;
}

// LD01. Audio has its own pinned connection so a large JPEG cannot block playback.
internal static class ScreenAudio
{
    private sealed class OutputCapture(MMDevice device) : WasapiCapture(device, false, 20)
    {
        protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
            base.GetAudioClientStreamFlags() | AudioClientStreamFlags.Loopback;
    }

    internal static byte[] Encode(ReadOnlySpan<byte> input, WaveFormat format, long timeUs)
    {
        int channels = format.Channels;
        bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32;
        if ((!floating && !(format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16))
            || channels < 1 || input.Length % format.BlockAlign != 0)
            throw new InvalidDataException("Unsupported Windows output format");
        int frames = input.Length / format.BlockAlign;
        if (frames < 1 || frames > 9600) throw new InvalidDataException("Invalid audio block");
        var packet = new byte[12 + frames * 4];
        BinaryPrimitives.WriteInt64BigEndian(packet, timeUs);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(8), frames * 4);
        for (int i = 0; i < frames; i++)
        {
            for (int c = 0; c < 2; c++)
            {
                int index = i * format.BlockAlign + Math.Min(c, channels - 1) * (floating ? 4 : 2);
                short sample = floating
                    ? (short)Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(input[index..]) * 32768f, -32768f, 32767f)
                    : BinaryPrimitives.ReadInt16LittleEndian(input[index..]);
                BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(12 + i * 4 + c * 2), sample);
            }
        }
        return packet;
    }

    internal static void CheckPhoneHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length != 8 || !header[..4].SequenceEqual("LD01"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(header[4..]) != 48000)
            throw new InvalidDataException("Unsupported phone audio");
    }

    internal static int PhoneBlockSize(ReadOnlySpan<byte> header)
    {
        int size = BinaryPrimitives.ReadInt32BigEndian(header[8..]);
        if (size is < 4 or > 38400 || size % 4 != 0) throw new InvalidDataException("Invalid phone audio block");
        return size;
    }

    internal static async Task PlayPhoneAsync(Stream stream, string ticket, Func<bool> allowed,
        Action<string> status, CancellationToken token, MirrorSound? sound = null)
    {
        if (!allowed()) return;
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(10));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(ticket), setup.Token).ConfigureAwait(false);
        var header = new byte[12];
        await stream.ReadExactlyAsync(header.AsMemory(0, 8), setup.Token).ConfigureAwait(false);
        CheckPhoneHeader(header.AsSpan(0, 8));
        if (!allowed()) return;
        using var player = new PhoneSpeaker();
        sound ??= new MirrorSound();
        status("Phone audio connected");
        byte[] data = new byte[38400];
        long? baseline = null;
        long previous = 0;
        bool audible = false;
        while (allowed() && !token.IsCancellationRequested)
        {
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            long sent = BinaryPrimitives.ReadInt64BigEndian(header);
            int count = PhoneBlockSize(header);
            if (sent < previous || sent > long.MaxValue / 2) throw new InvalidDataException("Invalid playback timestamp");
            await stream.ReadExactlyAsync(data.AsMemory(0, count), token).ConfigureAwait(false);
            if (!allowed() || token.IsCancellationRequested) break;
            long gap = (long)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency)) - sent;
            baseline = baseline == null || sent - previous > 1_000_000 ? gap :
                Math.Min(gap, baseline.Value + (sent - previous) / 2000);
            previous = sent;
            if (gap - baseline.Value > 65_000) continue;
            if (!player.Write(data, count, sound.Route)) continue;
            if (!audible && data.AsSpan(0, count).IndexOfAnyExcept((byte)0) >= 0)
            {
                audible = true;
                status("Phone audio received");
            }
        }
    }

    internal static async Task StreamAsync(Stream stream, string ticket, Func<bool> allowed, CancellationToken token, MirrorSound sound)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(8));
        byte[] proof = new byte[32];
        await stream.ReadExactlyAsync(proof, setup.Token).ConfigureAwait(false);
        if (!proof.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(ticket)) || !allowed()) return;

        byte[] header = new byte[8];
        "LD01"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), 48000);
        await stream.WriteAsync(header, setup.Token).ConfigureAwait(false);

        using var devices = new MMDeviceEnumerator();
        while (!token.IsCancellationRequested && allowed())
        {
            try
            {
                using var output = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (output == null)
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }
                await CaptureEndpointAsync(stream, devices, output, sound, allowed, token).ConfigureAwait(false);
            }
            catch (System.Runtime.InteropServices.COMException) when (!token.IsCancellationRequested)
            {
                // A Bluetooth handoff can leave Windows without a default output briefly.
                await Task.Delay(500, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task CaptureEndpointAsync(Stream stream, MMDeviceEnumerator devices, MMDevice output,
        MirrorSound sound, Func<bool> allowed, CancellationToken token)
    {
        var id = output.ID;
        using var capture = new OutputCapture(output);
        var format = capture.WaveFormat;
        if (format.SampleRate is < 8000 or > 192000) throw new InvalidDataException("Unsupported sample rate");
        var rate = new DesktopRate(format.SampleRate);
        var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(3)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
        });
        capture.DataAvailable += (_, e) =>
        {
            if (e.BytesRecorded == 0 || token.IsCancellationRequested || sound.Route.Target == "PC") return;
            try
            {
                long stamp = (long)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency));
                var data = rate.Normalize(Encode(e.Buffer.AsSpan(0, e.BytesRecorded), format, stamp));
                if (data != null) queue.Writer.TryWrite(data);
            }
            catch (Exception error) { queue.Writer.TryComplete(error); }
        };
        capture.RecordingStopped += (_, _) => queue.Writer.TryComplete();
        if (!allowed()) return;
        try
        {
            sound.Attach(output);
            capture.StartRecording();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                var tick = Task.Delay(400, stop.Token);
                var read = queue.Reader.WaitToReadAsync(stop.Token).AsTask();
                while (allowed() && !token.IsCancellationRequested)
                {
                    await Task.WhenAny(tick, read).ConfigureAwait(false);
                    if (tick.IsCompleted)
                    {
                        using var current = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                        if (current?.ID != id) return;
                        tick = Task.Delay(400, stop.Token);
                    }
                    if (!read.IsCompleted) continue;
                    if (!await read.ConfigureAwait(false))
                    {
                        await Task.Delay(250, token).ConfigureAwait(false);
                        return;
                    }
                    if (queue.Reader.TryRead(out var packet) && allowed() && sound.Route.Target != "PC")
                        await stream.WriteAsync(packet, token).ConfigureAwait(false);
                    read = queue.Reader.WaitToReadAsync(stop.Token).AsTask();
                }
            }
            finally { stop.Cancel(); }
        }
        finally
        {
            sound.Detach();
            capture.StopRecording();
        }
    }
}
