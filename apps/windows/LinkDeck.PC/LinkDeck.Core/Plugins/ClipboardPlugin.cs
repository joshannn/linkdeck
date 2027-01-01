using System;
using System.Text;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    public record ClipboardHistoryItem(string Text, DateTime Timestamp, bool IsFromRemote, bool Delivered = false);

    /// <summary>
    /// Handles clipboard synchronization:
    /// - Get/send clipboard on demand
    /// - Optional two-way auto-sync with echo suppression
    /// - In-memory history buffer (last 30 text items per pairing for one hour)
    /// - Small image support (max 1 MB)
    /// </summary>
    public class ClipboardPlugin : IPlugin, IDisposable
    {
        public string Name => "clipboard";
        public string PacketTypePrefix => "linkdeck.clipboard.";

        private readonly AppSettings _appSettings;
        private readonly ConnectionManager _connectionManager;
        private readonly FileTransferManager _fileTransferManager;

        private readonly ClipboardHistory _history = new();
        private System.Threading.Timer? _expiry;
        private volatile bool _stopped;

        public event Action<string>? ClipboardTextReceived;
        public event Action<Image>? ClipboardImageReceived;

        public ClipboardPlugin(
            AppSettings appSettings,
            ConnectionManager connectionManager,
            FileTransferManager fileTransferManager)
        {
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _fileTransferManager = fileTransferManager ?? throw new ArgumentNullException(nameof(fileTransferManager));
        }

        public Task InitializeAsync()
        {
            _connectionManager.DeviceForgotten += _history.Clear;
            _expiry = new System.Threading.Timer(_ => _history.Expire(), null, 30000, 30000);
            return Task.CompletedTask;
        }

        public IReadOnlyList<ClipboardHistoryItem> GetHistory(PairedDevice peer) =>
            _history.Read(peer.DeviceId, peer.CertFingerprint);

        public void ClearHistory(PairedDevice peer) => _history.Clear(peer.DeviceId, peer.CertFingerprint);

        internal static string? ReceiptId(Packet packet) =>
            packet.Body.ValueKind == JsonValueKind.Object && packet.Body.TryGetProperty("receiptId", out var field) &&
            field.ValueKind == JsonValueKind.String && field.GetString() is { Length: 32 } value &&
            value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? value : null;

        public async Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.ClipboardReceived:
                    if (ReceiptId(packet) is string receipt && connection.RemoteDeviceId is string id &&
                        connection.RemoteFingerprint is string fp && connection.Allows(packet.Type, false))
                        lock (_history) _history.Confirm(id, fp, connection.SessionToken, receipt);
                    break;

                case PacketTypes.ClipboardRequest:
                    await SendPcClipboardAsync(connection).ConfigureAwait(false);
                    break;

                case PacketTypes.ClipboardContent:
                    await ReceiveClipboardContentAsync(connection, packet).ConfigureAwait(false);
                    break;

                case PacketTypes.ClipboardHistory:
                    SendHistoryToDevice(connection);
                    break;
            }
        }

        private async Task SendPcClipboardAsync(DeviceConnection connection)
        {
            if (!connection.Allows(PacketTypes.ClipboardContent, true)) return;
            string? text = GetClipboardTextOnSta();
            if (!string.IsNullOrEmpty(text))
            {
                QueueText(connection, text);
            }
            else
            {
                using var image = GetClipboardImageOnSta();
                if (image != null)
                {
                    await SendClipboardImageAsync(connection, image).ConfigureAwait(false);
                }
            }
        }

        private async Task<bool> SendClipboardImageAsync(DeviceConnection connection, Image image)
        {
            try
            {
                if (image.Width > 4096 || image.Height > 4096) return false;
                var ms = new MemoryStream();
                image.Save(ms, ImageFormat.Png);
                var length = ms.Length;

                if (length > 1048576) // 1 MB cap
                {
                    ms.Dispose();
                    FileLogger.Warning("ClipboardPlugin", $"Clipboard image exceeds 1 MB ({length} bytes). Skipping.");
                    return false;
                }

                ms.Position = 0;
                string transferId = Guid.NewGuid().ToString("N");
                var (port, checksum) = await _fileTransferManager.StartSendSessionAsync(
                    transferId: transferId,
                    sourceStream: ms,
                    totalBytes: length,
                    fileName: "clipboard.png",
                    peer: connection, packetType: PacketTypes.ClipboardContent
                ).ConfigureAwait(false);

                var body = JsonSerializer.SerializeToElement(new { isImage = true, transferId });
                return connection.Send(new Packet
                {
                    Type = PacketTypes.ClipboardContent,
                    Body = body,
                    PayloadSize = length,
                    PayloadPort = port,
                    PayloadChecksum = checksum
                });
            }
            catch (Exception ex)
            {
                FileLogger.Warning("ClipboardPlugin", $"Failed to send clipboard image: {ex.Message}");
                return false;
            }
        }

        private async Task ReceiveClipboardContentAsync(DeviceConnection connection, Packet packet)
        {
            var body = packet.Body;
            bool isImage = body.TryGetProperty("isImage", out var imgProp) && imgProp.GetBoolean();

            if (!isImage)
            {
                string text = body.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? "" : "";
                if (!string.IsNullOrEmpty(text))
                {
                    if (!connection.Allows(PacketTypes.ClipboardContent, false) || !SetClipboardTextOnSta(text, connection)) return;
                    RecordHistory(connection, text, true);
                    if (ReceiptId(packet) is string receiptId)
                        connection.Send(new Packet { Type = PacketTypes.ClipboardReceived,
                            Body = JsonSerializer.SerializeToElement(new { receiptId }) });
                    ClipboardTextReceived?.Invoke(text);
                    FileLogger.Info("ClipboardPlugin", $"Received remote clipboard text ({text.Length} chars)");
                }
            }
            else
            {
                // Receive image payload
                if (packet.PayloadPort > 0 && packet.PayloadSize > 0 && packet.PayloadSize <= 1048576)
                {
                    string transferId = Guid.NewGuid().ToString("N");
                    string? downloadedFile = await _fileTransferManager.ReceivePayloadAsync(
                        transferId: transferId,
                        host: connection.RemoteEndpoint.Address.ToString(),
                        port: packet.PayloadPort,
                        fileName: $"clipboard-{transferId}.png",
                        expectedBytes: packet.PayloadSize,
                        expectedChecksum: packet.PayloadChecksum,
                        peer: connection, packetType: PacketTypes.ClipboardContent
                    ).ConfigureAwait(false);

                    if (downloadedFile != null && File.Exists(downloadedFile))
                    {
                        try
                        {
                            using var stream = File.OpenRead(downloadedFile);
                            var header = new byte[24];
                            stream.ReadExactly(header);
                            if (!ValidImageHeader(header) || !connection.Allows(packet.Type, false)) return;
                            stream.Position = 0;
                            using var img = Image.FromStream(stream);
                            using var copy = new Bitmap(img);
                            if (SetClipboardImageOnSta(copy, connection)) ClipboardImageReceived?.Invoke(copy);
                        }
                        catch (Exception ex)
                        {
                            FileLogger.Warning("ClipboardPlugin", $"Error setting clipboard image: {ex.Message}");
                        }
                        finally
                        {
                            try { File.Delete(downloadedFile); } catch (IOException) { }
                        }
                    }
                }
            }
        }

        internal static bool ValidImageHeader(ReadOnlySpan<byte> header) =>
            header.Length >= 24 && header[..16].SequenceEqual(new byte[]
                { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 }) &&
            BinaryPrimitives.ReadInt32BigEndian(header[16..]) is > 0 and <= 4096 &&
            BinaryPrimitives.ReadInt32BigEndian(header[20..]) is > 0 and <= 4096;

        // Invoked on the tray STA after Windows reports a clipboard change.
        public void ClipboardChanged()
        {
            if (_stopped || !_appSettings.Data.AutoClipboardSync) return;
            var peers = _connectionManager.GetActiveConnections().Values
                .Where(peer => peer.Allows(PacketTypes.ClipboardContent, true)).ToArray();
            if (peers.Length == 0) return;
            var data = Clipboard.GetDataObject();
            if (data == null || data.GetDataPresent(RemoteMarker) || IsExcluded(data)) return;
            if (data.GetData(DataFormats.UnicodeText) is string text && text.Length > 0)
                foreach (var peer in peers) QueueText(peer, text);
        }

        private const string RemoteMarker = "LinkDeck.RemoteText";
        private static bool IsExcluded(IDataObject data) =>
            data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
            Disallowed(data, "CanIncludeInClipboardHistory") ||
            Disallowed(data, "CanUploadToCloudClipboard");

        private static bool Disallowed(IDataObject data, string format)
        {
            if (!data.GetDataPresent(format)) return false;
            // Unknown representations of a privacy hint stay local.
            return data.GetData(format) switch
            {
                int flag => flag != 1,
                MemoryStream value when value.Length == 4 => BitConverter.ToInt32(value.ToArray()) != 1,
                _ => true
            };
        }

        private void RecordHistory(DeviceConnection peer, string text, bool fromRemote, string? receipt = null)
        {
            if (peer.RemoteDeviceId is string id && peer.RemoteFingerprint is string fingerprint)
                _history.Record(id, fingerprint, text, fromRemote,
                    () => !_stopped && peer.Allows(PacketTypes.ClipboardContent, !fromRemote), peer.SessionToken, receipt);
        }

        private bool QueueText(DeviceConnection peer, string text)
        {
            if (text.Length == 0 || text.Length > Packet.MaxPacketSize) return false;
            var receiptId = Guid.NewGuid().ToString("N");
            var body = JsonSerializer.SerializeToElement(new { text, isImage = false, receiptId });
            var packet = new Packet { Type = PacketTypes.ClipboardContent, Body = body };
            if (Encoding.UTF8.GetByteCount(packet.ToJson()) > Packet.MaxPacketSize) return false;
            lock (_history)
            {
                if (!peer.Send(packet)) return false;
                RecordHistory(peer, text, false, receiptId);
            }
            return true;
        }

        public async Task<bool> SendCurrentAsync(DeviceConnection peer)
        {
            if (!peer.Allows(PacketTypes.ClipboardContent, true)) return false;
            var data = Clipboard.GetDataObject();
            if (data == null || IsExcluded(data)) return false;
            if (data.GetData(DataFormats.UnicodeText) is string text && text.Length > 0) return QueueText(peer, text);
            if (data.GetData(DataFormats.Bitmap) is not Image bitmap) return false;
            using var copy = new Bitmap(bitmap);
            return await Task.Run(() => SendClipboardImageAsync(peer, copy));
        }

        public bool RequestRemoteClipboard(DeviceConnection peer) =>
            peer.Allows(PacketTypes.ClipboardContent, false) &&
            peer.Send(new Packet { Type = PacketTypes.ClipboardRequest, Body = JsonSerializer.SerializeToElement(new { }) });

        private void SendHistoryToDevice(DeviceConnection connection)
        {
            if (connection.RemoteDeviceId is not string id || connection.RemoteFingerprint is not string fp ||
                !connection.Allows(PacketTypes.ClipboardHistory, true)) return;
            var history = _history.Read(id, fp);
            var items = new List<object>();
            var packet = new Packet { Type = PacketTypes.ClipboardHistory, Body = JsonSerializer.SerializeToElement(new { items }) };
            foreach (var h in history)
            {
                items.Add(new { text = h.Text, timestamp = new DateTimeOffset(h.Timestamp).ToUnixTimeMilliseconds() });
                var next = packet with { Body = JsonSerializer.SerializeToElement(new { items }) };
                if (Encoding.UTF8.GetByteCount(next.ToJson()) > Packet.MaxPacketSize) break;
                packet = next;
            }
            connection.Send(packet);
        }

        // --- STA Thread Safe Clipboard Helpers ---

        private static string? GetClipboardTextOnSta()
        {
            string? result = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var data = Clipboard.GetDataObject();
                    if (data != null && !IsExcluded(data)) result = data.GetData(DataFormats.UnicodeText) as string;
                }
                catch { }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(1000);
            return result;
        }

        private static bool SetClipboardTextOnSta(string text, DeviceConnection peer)
        {
            bool succeeded = false;
            string? lastError = null;
            var thread = new Thread(() =>
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    try
                    {
                        if (!peer.Allows(PacketTypes.ClipboardContent, false)) return;
                        var data = new DataObject();
                        data.SetText(text, TextDataFormat.UnicodeText);
                        data.SetData(RemoteMarker, new MemoryStream(new byte[] { 1 }));
                        Clipboard.SetDataObject(data, true);
                        succeeded = true;
                        return;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                        Thread.Sleep(40 * (attempt + 1));
                    }
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(3000))
            {
                FileLogger.Warning("ClipboardPlugin", "Timed out while applying remote clipboard text");
                return false;
            }

            if (!succeeded)
                FileLogger.Warning("ClipboardPlugin", $"Could not apply remote clipboard text: {lastError ?? "clipboard unavailable"}");
            return succeeded;
        }

        private static Image? GetClipboardImageOnSta()
        {
            Image? result = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Clipboard.GetDataObject() is { } data && !IsExcluded(data) && Clipboard.ContainsImage())
                    {
                        result = Clipboard.GetImage();
                    }
                }
                catch { }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(1000);
            return result;
        }

        private static bool SetClipboardImageOnSta(Image image, DeviceConnection peer)
        {
            var applied = false;
            var thread = new Thread(() =>
            {
                try
                {
                    if (!peer.Allows(PacketTypes.ClipboardContent, false)) return;
                    Clipboard.SetImage(image);
                    applied = true;
                }
                catch { }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread.Join(3000) && applied;
        }

        public Task ShutdownAsync()
        {
            _stopped = true;
            _connectionManager.DeviceForgotten -= _history.Clear;
            _expiry?.Dispose();
            _history.ClearAll();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            ShutdownAsync();
            GC.SuppressFinalize(this);
        }
    }
}
