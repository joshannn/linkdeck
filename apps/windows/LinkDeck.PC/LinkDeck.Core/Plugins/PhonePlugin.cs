using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    public record SmsMessage(string Text, long DateMs, bool IsIncoming);
    public record SmsConversation(string Number, string Name, List<SmsMessage> Messages);
    public record ActiveCall(string Number, string Name, string EventState, DateTime Timestamp);

    /// <summary>
    /// Handles telephony events and SMS:
    /// - Incoming call popups with Mute Ringer and Reject actions
    /// - Viewing SMS threads and sending SMS from PC through Android
    /// </summary>
    public class PhonePlugin : IPlugin
    {
        public string Name => "phone";
        public string PacketTypePrefix => "linkdeck.phone.";

        private readonly ConnectionManager _connectionManager;

        public ActiveCall? CurrentCall { get; private set; }
        public List<SmsConversation> Conversations { get; private set; } = new();

        public event Action<ActiveCall>? IncomingCallChanged;
        public event Action<List<SmsConversation>>? SmsListUpdated;
        public event Action<string, string>? SmsStatusReceived; // number, status

        public PhonePlugin(ConnectionManager connectionManager)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.PhoneCall:
                    HandleCallEvent(packet);
                    break;

                case PacketTypes.PhoneSmsList:
                    HandleSmsList(packet);
                    break;

                case PacketTypes.PhoneSmsSent:
                    HandleSmsSentStatus(packet);
                    break;
            }

            return Task.CompletedTask;
        }

        private void HandleCallEvent(Packet packet)
        {
            var body = packet.Body;
            string evt = body.TryGetProperty("event", out var eP) ? eP.GetString()?.ToLowerInvariant() ?? "" : "";
            string number = body.TryGetProperty("number", out var numP) ? numP.GetString() ?? "" : "";
            string name = body.TryGetProperty("name", out var nameP) ? nameP.GetString() ?? number : number;

            if (evt == "ringing")
            {
                CurrentCall = new ActiveCall(number, name, "ringing", DateTime.Now);
                FileLogger.Info("PhonePlugin", $"Incoming call ringing: {name} ({number})");
                IncomingCallChanged?.Invoke(CurrentCall);
            }
            else if (evt == "ended" || evt == "answered")
            {
                CurrentCall = new ActiveCall(number, name, evt, DateTime.Now);
                IncomingCallChanged?.Invoke(CurrentCall);
                if (evt == "ended")
                {
                    CurrentCall = null;
                }
            }
        }

        private void HandleSmsList(Packet packet)
        {
            try
            {
                var convos = new List<SmsConversation>();
                if (packet.Body.TryGetProperty("conversations", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var cEl in cArr.EnumerateArray())
                    {
                        string number = cEl.TryGetProperty("number", out var numP) ? numP.GetString() ?? "" : "";
                        string name = cEl.TryGetProperty("name", out var nameP) ? nameP.GetString() ?? number : number;
                        var msgs = new List<SmsMessage>();

                        if (cEl.TryGetProperty("messages", out var mArr) && mArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var mEl in mArr.EnumerateArray())
                            {
                                string text = mEl.TryGetProperty("text", out var tP) ? tP.GetString() ?? "" : "";
                                long date = mEl.TryGetProperty("date", out var dP) && dP.TryGetInt64(out var dv) ? dv : 0;
                                bool inc = mEl.TryGetProperty("incoming", out var inP) && inP.GetBoolean();
                                msgs.Add(new SmsMessage(text, date, inc));
                            }
                        }

                        convos.Add(new SmsConversation(number, name, msgs));
                    }
                }

                Conversations = convos;
                SmsListUpdated?.Invoke(convos);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("PhonePlugin", $"Error parsing SMS list: {ex.Message}");
            }
        }

        private void HandleSmsSentStatus(Packet packet)
        {
            string number = packet.Body.TryGetProperty("number", out var nP) ? nP.GetString() ?? "" : "";
            string status = packet.Body.TryGetProperty("status", out var sP) ? sP.GetString() ?? "" : "";
            SmsStatusReceived?.Invoke(number, status);
        }

        // --- Outgoing Commands from PC to Phone ---

        public void MuteCallRinger(string deviceId)
        {
            var body = JsonSerializer.SerializeToElement(new { action = "mute" });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.PhoneCallAction, Body = body });
            FileLogger.Info("PhonePlugin", "Sent mute ringer command to phone");
        }

        public void RejectCall(string deviceId)
        {
            var body = JsonSerializer.SerializeToElement(new { action = "reject" });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.PhoneCallAction, Body = body });
            FileLogger.Info("PhonePlugin", "Sent reject call command to phone");
        }

        public void RequestSmsList(string deviceId)
        {
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.PhoneSmsList, Body = JsonSerializer.SerializeToElement(new { }) });
        }

        public void SendSms(string deviceId, string recipientNumber, string text)
        {
            var body = JsonSerializer.SerializeToElement(new { number = recipientNumber, text });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.PhoneSmsSend, Body = body });
            FileLogger.Info("PhonePlugin", $"Sent SMS to {recipientNumber} via phone");
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
