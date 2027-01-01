using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LinkDeck.Core.Protocol
{
    /// <summary>
    /// Standard packet structure for all LinkDeck communication over TLS TCP.
    /// Max packet size: 131,072 bytes (128 KB) excluding separate payload socket transfers.
    /// </summary>
    public record Packet
    {
        public const int MaxPacketSize = 131072; // 128 KB
        public const int TcpPort = 17160;
        public const int UdpPort = 17160;
        public const int FilePortMin = 17161;
        public const int FilePortMax = 17260;
        public const int ProtocolVersion = 1;
        public const int HeartbeatIntervalMs = 10000;
        public const int HeartbeatTimeoutMs = 25000;
        public const int ReconnectInitialMs = 1000;
        public const int ReconnectMaxMs = 30000;
        public const double ReconnectMultiplier = 2.0;
        public const int PairingTimeoutMs = 60000;
        public const int MaxPacketsPerSecond = 60;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PropertyNameCaseInsensitive = true
        };

        [JsonPropertyName("id")]
        public long Id { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        [JsonPropertyName("type")]
        public string Type { get; init; } = "";

        [JsonPropertyName("body")]
        public JsonElement Body { get; init; } = default;

        [JsonPropertyName("payloadSize")]
        public long PayloadSize { get; init; } = 0L;

        [JsonPropertyName("payloadPort")]
        public int PayloadPort { get; init; } = 0;

        [JsonPropertyName("payloadChecksum")]
        public string PayloadChecksum { get; init; } = "";

        // --- Static Factory Methods ---

        public static Packet Identity(string deviceId, string deviceName, string deviceType, int tcpPort, IEnumerable<string> plugins)
        {
            var bodyObj = new
            {
                deviceId,
                deviceName,
                deviceType,
                protocolVersion = ProtocolVersion,
                fileResume = 1,
                tcpPort,
                plugins
            };
            var bodyJson = JsonSerializer.SerializeToElement(bodyObj, JsonOptions);
            return new Packet
            {
                Type = PacketTypes.Identity,
                Body = bodyJson
            };
        }

        public static Packet Ping(long timestamp = 0)
        {
            if (timestamp == 0) timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var bodyObj = new { timestamp };
            return new Packet
            {
                Type = PacketTypes.HeartbeatPing,
                Body = JsonSerializer.SerializeToElement(bodyObj, JsonOptions)
            };
        }

        public static Packet Pong(long origTimestamp)
        {
            var bodyObj = new { timestamp = origTimestamp };
            return new Packet
            {
                Type = PacketTypes.HeartbeatPong,
                Body = JsonSerializer.SerializeToElement(bodyObj, JsonOptions)
            };
        }

        public static Packet PairRequest() => new() { Type = PacketTypes.PairRequest, Body = EmptyBody() };

        public static Packet PairAccept() => new() { Type = PacketTypes.PairAccept, Body = EmptyBody() };

        public static Packet PairReject(string reason = "user_rejected")
        {
            var bodyObj = new { reason };
            return new Packet
            {
                Type = PacketTypes.PairReject,
                Body = JsonSerializer.SerializeToElement(bodyObj, JsonOptions)
            };
        }

        public static Packet PairUnpair() => new() { Type = PacketTypes.PairUnpair, Body = EmptyBody() };

        private static JsonElement EmptyBody() => JsonSerializer.SerializeToElement(new { }, JsonOptions);

        public static Packet? FromJson(string jsonString)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(jsonString) || jsonString.Length > MaxPacketSize)
                    return null;

                return JsonSerializer.Deserialize<Packet>(jsonString, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public string ToJson()
        {
            return JsonSerializer.Serialize(this, JsonOptions);
        }
    }

    /// <summary>
    /// Type constants for all LinkDeck protocol packet messages.
    /// </summary>
    public static class PacketTypes
    {
        public const string Identity = "linkdeck.identity";

        // Pairing
        public const string PairRequest = "linkdeck.pair.request";
        public const string PairAccept = "linkdeck.pair.accept";
        public const string PairReject = "linkdeck.pair.reject";
        public const string PairUnpair = "linkdeck.pair.unpair";

        // Heartbeat
        public const string HeartbeatPing = "linkdeck.heartbeat.ping";
        public const string HeartbeatPong = "linkdeck.heartbeat.pong";

        // Media
        public const string MediaRequest = "linkdeck.media.request";
        public const string MediaState = "linkdeck.media.state";
        public const string MediaCommand = "linkdeck.media.command";
        public const string MediaAlbumArt = "linkdeck.media.albumart";

        // Volume
        public const string VolumeRequest = "linkdeck.volume.request";
        public const string VolumeState = "linkdeck.volume.state";
        public const string VolumeSet = "linkdeck.volume.set";

        // Clipboard
        public const string ClipboardContent = "linkdeck.clipboard.content";
        public const string ClipboardRequest = "linkdeck.clipboard.request";
        public const string ClipboardReceived = "linkdeck.clipboard.received";
        public const string ClipboardHistory = "linkdeck.clipboard.history";

        // Power
        public const string PowerCommand = "linkdeck.power.command";
        public const string PowerAck = "linkdeck.power.ack";

        // Input
        public const string InputMouse = "linkdeck.input.mouse";
        public const string InputKeyboard = "linkdeck.input.keyboard";
        public const string InputPresentation = "linkdeck.input.presentation";

        // Notifications
        public const string NotificationPost = "linkdeck.notification.post";
        public const string NotificationDismiss = "linkdeck.notification.dismiss";
        public const string NotificationReply = "linkdeck.notification.reply";
        public const string NotificationConfig = "linkdeck.notification.config";

        // Phone / Calls / SMS
        public const string PhoneCall = "linkdeck.phone.call";
        public const string PhoneCallAction = "linkdeck.phone.callaction";
        public const string PhoneCallLogList = "linkdeck.phone.calllog.list";
        public const string PhoneSmsList = "linkdeck.phone.sms.list";
        public const string PhoneSmsSend = "linkdeck.phone.sms.send";
        public const string PhoneSmsSent = "linkdeck.phone.sms.sent";

        // Files
        public const string FileSend = "linkdeck.file.send";
        public const string FileReceived = "linkdeck.file.received";
        public const string FileBrowseRequest = "linkdeck.file.browse.request";
        public const string FileBrowseList = "linkdeck.file.browse.list";
        public const string FileBrowseDownload = "linkdeck.file.browse.download";

        // Status
        public const string StatusRequest = "linkdeck.status.request";
        public const string StatusPc = "linkdeck.status.pc";
        public const string StatusPhone = "linkdeck.status.phone";

        // Commands
        public const string CommandList = "linkdeck.command.list";
        public const string CommandExecute = "linkdeck.command.execute";
        public const string CommandResult = "linkdeck.command.result";

        // Find Phone
        public const string FindPhoneRing = "linkdeck.findphone.ring";
        public const string FindPhoneStop = "linkdeck.findphone.stop";

        // Screenshot
        public const string ScreenshotRequest = "linkdeck.screenshot.request";
        public const string ScreenshotResult = "linkdeck.screenshot.result";

        // Interactive screen sharing (control messages use the paired TLS channel;
        // JPEG frames use a separate mutually authenticated TLS stream).
        public const string ScreenShareRequest = "linkdeck.screen.request";
        public const string ScreenShareAccept = "linkdeck.screen.accept";
        public const string ScreenShareReject = "linkdeck.screen.reject";
        public const string ScreenShareStop = "linkdeck.screen.stop";
        public const string ScreenShareControl = "linkdeck.screen.control";
        public const string ScreenShareInput = "linkdeck.screen.input";

        // WoL
        public const string WolSend = "linkdeck.wol.send";

        // Mic
        public const string MicToggle = "linkdeck.mic.toggle";
        public const string MicState = "linkdeck.mic.state";

        // Lock
        public const string LockCommand = "linkdeck.lock.command";
        public const string LockResult = "linkdeck.lock.result";

        // Ping
        public const string PingRequest = "linkdeck.ping.request";
        public const string PingResponse = "linkdeck.ping.response";
    }
}
