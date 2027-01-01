using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    public record SmsMessage(string Text, long DateMs, bool IsIncoming);
    public record SmsConversation(string Number, string Name, List<SmsMessage> Messages)
    {
        public string DisplayText => string.IsNullOrWhiteSpace(Name) || Name == Number ? Number : $"{Name} ({Number})";
    }
    public record PhoneCallRecord(string Number, string Name, string Type, long DateMs, long DurationSeconds);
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

        public event Action<DeviceConnection, ActiveCall>? IncomingCallChanged;
        public event Action<DeviceConnection, List<SmsConversation>>? SmsListUpdated;
        public event Action<DeviceConnection, List<PhoneCallRecord>>? CallLogUpdated;
        public event Action<DeviceConnection, string, string>? PhoneDataRequestFailed;
        public event Action<DeviceConnection, string, string>? SmsStatusReceived; // number, status

        public static bool CanReceive(DeviceConnection source) => source.Allows(PacketTypes.PhoneCall, false);

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.PhoneCall:
                    HandleCallEvent(connection, packet);
                    break;

                case PacketTypes.PhoneSmsList:
                    HandleSmsList(connection, packet);
                    break;

                case PacketTypes.PhoneCallLogList:
                    HandleCallLogList(connection, packet);
                    break;

                case PacketTypes.PhoneSmsSent:
                    HandleSmsSentStatus(connection, packet);
                    break;
            }

            return Task.CompletedTask;
        }

        private void HandleCallEvent(DeviceConnection connection, Packet packet)
        {
            var body = packet.Body;
            string evt = body.TryGetProperty("event", out var eP) ? eP.GetString()?.ToLowerInvariant() ?? "" : "";
            string number = body.TryGetProperty("number", out var numP) ? numP.GetString() ?? "" : "";
            string name = body.TryGetProperty("name", out var nameP) ? nameP.GetString() ?? number : number;

            if (evt is "ringing" or "ended" or "answered")
                IncomingCallChanged?.Invoke(connection, new ActiveCall(number, name, evt, DateTime.Now));
        }

        private void HandleSmsList(DeviceConnection connection, Packet packet)
        {
            try
            {
                if (packet.Body.TryGetProperty("status", out var statusElement) &&
                    statusElement.GetString() is { Length: > 0 } status && status != "ok")
                {
                    PhoneDataRequestFailed?.Invoke(connection, "Messages", status);
                    return;
                }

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

                SmsListUpdated?.Invoke(connection, convos);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("PhonePlugin", $"Error parsing SMS list: {ex.Message}");
            }
        }

        private void HandleCallLogList(DeviceConnection connection, Packet packet)
        {
            try
            {
                if (packet.Body.TryGetProperty("status", out var statusElement) &&
                    statusElement.GetString() is { Length: > 0 } status && status != "ok")
                {
                    PhoneDataRequestFailed?.Invoke(connection, "Call history", status);
                    return;
                }

                var calls = new List<PhoneCallRecord>();
                if (packet.Body.TryGetProperty("calls", out var callArray) && callArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var call in callArray.EnumerateArray())
                    {
                        string number = call.TryGetProperty("number", out var numberElement) ? numberElement.GetString() ?? "" : "";
                        string name = call.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? number : number;
                        string type = call.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? "other" : "other";
                        long date = call.TryGetProperty("date", out var dateElement) && dateElement.TryGetInt64(out var dateValue) ? dateValue : 0;
                        long duration = call.TryGetProperty("durationSeconds", out var durationElement) && durationElement.TryGetInt64(out var durationValue) ? durationValue : 0;
                        calls.Add(new PhoneCallRecord(number, name, type, date, duration));
                    }
                }

                CallLogUpdated?.Invoke(connection, calls);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("PhonePlugin", $"Error parsing call history: {ex.Message}");
            }
        }

        private void HandleSmsSentStatus(DeviceConnection connection, Packet packet)
        {
            string number = packet.Body.TryGetProperty("number", out var nP) ? nP.GetString() ?? "" : "";
            string status = packet.Body.TryGetProperty("status", out var sP) ? sP.GetString() ?? "" : "";
            SmsStatusReceived?.Invoke(connection, number, status);
        }

        // --- Outgoing Commands from PC to Phone ---

        public void MuteCallRinger(DeviceConnection connection)
        {
            var body = JsonSerializer.SerializeToElement(new { action = "mute" });
            connection.Send(new Packet { Type = PacketTypes.PhoneCallAction, Body = body });
        }

        public void RejectCall(DeviceConnection connection)
        {
            var body = JsonSerializer.SerializeToElement(new { action = "reject" });
            connection.Send(new Packet { Type = PacketTypes.PhoneCallAction, Body = body });
        }

        public void RequestSmsList(DeviceConnection connection)
        {
            connection.Send(new Packet { Type = PacketTypes.PhoneSmsList, Body = JsonSerializer.SerializeToElement(new { }) });
        }

        public void RequestCallLogList(DeviceConnection connection)
        {
            connection.Send(new Packet { Type = PacketTypes.PhoneCallLogList, Body = JsonSerializer.SerializeToElement(new { }) });
        }

        public bool SendSms(DeviceConnection connection, string recipientNumber, string text)
        {
            var body = JsonSerializer.SerializeToElement(new { number = recipientNumber, text });
            return connection.Send(new Packet { Type = PacketTypes.PhoneSmsSend, Body = body });
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
