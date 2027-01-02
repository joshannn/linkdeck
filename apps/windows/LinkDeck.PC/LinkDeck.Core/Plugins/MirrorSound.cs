using NAudio.CoreAudioApi;

namespace LinkDeck.Core.Plugins;

internal sealed record MirrorRoute(string Target = "BOTH", int DelayMs = 0)
{
    internal static MirrorRoute? Parse(string target, int delayMs, bool phoneSource, bool volumeAccess)
    {
        if (target is not ("PHONE" or "PC" or "BOTH") || delayMs is < 0 or > 500) return null;
        if (!phoneSource && target == "PHONE" && !volumeAccess) return null;
        return new(target, phoneSource && target == "BOTH" ? delayMs : 0);
    }
}

// Each share owns its playback choice. Never undo a mute that predates the share.
internal sealed class MirrorSound
{
    private readonly object _gate = new();
    private MMDevice? _output;
    private bool _mutedByUs;
    private bool _ended;
    private volatile MirrorRoute _route = new();
    public MirrorRoute Route => _route;

    public bool Change(MirrorRoute route)
    {
        lock (_gate)
        {
            if (_ended) return false;
            try
            {
                if (_output != null && route.Target != _route.Target) ApplyMute(route.Target == "PHONE");
                _route = route;
                return true;
            }
            catch { return false; }
        }
    }

    private void ApplyMute(bool mute)
    {
        if (_output == null) return;
        if (mute && !_output.AudioEndpointVolume.Mute)
        {
            _output.AudioEndpointVolume.Mute = true;
            _mutedByUs = true;
        }
        else if (!mute && _mutedByUs)
        {
            if (_output.AudioEndpointVolume.Mute) _output.AudioEndpointVolume.Mute = false;
            _mutedByUs = false;
        }
    }

    // Only desktop capture attaches a system output. The phone receiver gates its own samples.
    public void Attach(MMDevice output)
    {
        lock (_gate)
        {
            if (_ended) return;
            _output = output;
            ApplyMute(_route.Target == "PHONE");
        }
    }

    public void Detach(bool ending = false)
    {
        lock (_gate)
        {
            if (ending) _ended = true;
            try { ApplyMute(false); }
            catch (Exception) { /* The endpoint may have been physically removed. */ }
            _mutedByUs = false;
            _output = null;
        }
    }
}

// PCM16 stereo at 48 kHz. Delay only the Windows sink. A route change drops old samples.
internal sealed class PhonePlaybackDelay
{
    private byte[] _ring = [];
    private int _position;
    private MirrorRoute? _last;

    public bool Process(Span<byte> pcm, MirrorRoute route)
    {
        if (route != _last)
        {
            _last = route;
            _ring = new byte[192 * route.DelayMs];
            _position = 0;
        }
        if (route.Target == "PHONE") return false;
        while (!pcm.IsEmpty && _ring.Length > 0)
        {
            int count = Math.Min(pcm.Length, _ring.Length - _position);
            var segment = _ring.AsSpan(_position, count);
            for (int i = 0; i < count; i++) (segment[i], pcm[i]) = (pcm[i], segment[i]);
            pcm = pcm[count..];
            _position = (_position + count) % _ring.Length;
        }
        return true;
    }
}
