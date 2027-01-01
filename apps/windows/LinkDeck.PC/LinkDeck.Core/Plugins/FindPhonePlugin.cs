using System;
using System.Media;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins;

internal sealed class RingSession(object owner, long started)
{
    internal bool OwnedBy(object peer) => ReferenceEquals(owner, peer);
    internal bool Active(object peer, long now, bool allowed) =>
        OwnedBy(peer) && allowed && now - started is >= 0 and < 30000;
}

public sealed class FindPhonePlugin : IPlugin
{
    public string Name => "findphone";
    public string PacketTypePrefix => "linkdeck.findphone.";
    private readonly object _gate = new();
    private RingSession? _session;
    private System.Threading.Timer? _timer;
    private bool _stopped;
    public event Action? PcRinging;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task HandlePacketAsync(DeviceConnection peer, Packet packet)
    {
        // A legacy Android dismissal has no target. It cannot silence a PC alarm.
        if (packet.Body.ValueKind != JsonValueKind.Object ||
            !packet.Body.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.String ||
            target.GetString() != "pc") return Task.CompletedTask;

        lock (_gate)
        {
            if (_stopped || !peer.Allows(packet.Type, false)) return Task.CompletedTask;
            if (packet.Type == PacketTypes.FindPhoneStop && _session?.OwnedBy(peer) == true)
                StopLocal();
            else if (packet.Type == PacketTypes.FindPhoneRing && _session == null)
            {
                var alarm = new RingSession(peer, Environment.TickCount64);
                _session = alarm;
                _timer = new System.Threading.Timer(_ => Tick(alarm, peer), null, 0, 1000);
                PcRinging?.Invoke();
            }
        }
        return Task.CompletedTask;
    }

    private void Tick(RingSession alarm, DeviceConnection peer)
    {
        lock (_gate)
        {
            if (_session != alarm) return;
            if (!alarm.Active(peer, Environment.TickCount64, peer.Allows(PacketTypes.FindPhoneRing, false)))
            {
                StopLocal();
                return;
            }
            try { SystemSounds.Exclamation.Play(); }
            catch (Exception) { StopLocal(); }
        }
    }

    public static bool RingPhone(DeviceConnection peer, bool start) => peer.Send(new Packet
    {
        Type = start ? PacketTypes.FindPhoneRing : PacketTypes.FindPhoneStop,
        Body = JsonSerializer.SerializeToElement(new { target = "phone" })
    });

    public void StopLocal()
    {
        lock (_gate)
        {
            _session = null;
            _timer?.Dispose();
            _timer = null;
        }
    }

    public Task ShutdownAsync()
    {
        lock (_gate) { _stopped = true; StopLocal(); }
        return Task.CompletedTask;
    }
}
