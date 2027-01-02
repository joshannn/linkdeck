using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace LinkDeck.Core.Plugins;

// The wire rate stays fixed for the life of the TLS stream, even across 44.1/48 kHz switches.
internal sealed class DesktopRate(int rate)
{
    private readonly BufferedWaveProvider _source = new(new WaveFormat(rate, 16, 2)) { ReadFully = false };
    private IWaveProvider? _resampler;

    public byte[]? Normalize(byte[] block)
    {
        if (rate == 48000) return block;
        _resampler ??= new WdlResamplingSampleProvider(_source.ToSampleProvider(), 48000).ToWaveProvider16();
        _source.AddSamples(block, 12, block.Length - 12);
        var result = new byte[12 + Math.Min(38400, 4 * (64 + (block.Length - 12) / 4 * 48000 / rate))];
        int bytes = _resampler.Read(result, 12, result.Length - 12);
        if (bytes == 0) return null;
        block.AsSpan(0, 8).CopyTo(result);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(8), bytes);
        Array.Resize(ref result, bytes + 12);
        return result;
    }
}

internal sealed class PhoneSpeaker : IDisposable
{
    private readonly MMDeviceEnumerator _devices = new();
    private MMDevice? _device;
    private WasapiOut? _player;
    private readonly BufferedWaveProvider _queue = new(new WaveFormat(48000, 16, 2))
    {
        BufferDuration = TimeSpan.FromMilliseconds(150), DiscardOnBufferOverflow = true
    };
    private long _nextCheck;
    private readonly PhonePlaybackDelay _delay = new();
    private MirrorRoute? _route;

    private void CheckEndpoint()
    {
        if (Environment.TickCount64 < _nextCheck) return;
        _nextCheck = Environment.TickCount64 + 500;
        try
        {
            using var current = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (_device?.ID == current.ID && _player?.PlaybackState == PlaybackState.Playing) return;
            CloseOutput();
            _device = _devices.GetDevice(current.ID);
            _player = new WasapiOut(_device, AudioClientShareMode.Shared, true, 60);
            _player.Init(_queue);
            _player.Play();
        }
        catch (Exception) { CloseOutput(); } // Retry while an endpoint is reconnecting.
    }

    public bool Write(byte[] data, int count, MirrorRoute route)
    {
        if (_route != route)
        {
            _queue.ClearBuffer();
            _route = route;
        }
        if (!_delay.Process(data.AsSpan(0, count), route)) return false;
        CheckEndpoint();
        if (_player == null) return false;
        if (_queue.BufferedDuration.TotalMilliseconds > 80) _queue.ClearBuffer();
        _queue.AddSamples(data, 0, count);
        return true;
    }

    private void CloseOutput()
    {
        try { _player?.Dispose(); } catch { }
        _player = null;
        _device?.Dispose();
        _device = null;
        _queue.ClearBuffer();
    }

    public void Dispose()
    {
        CloseOutput();
        _devices.Dispose();
    }
}
