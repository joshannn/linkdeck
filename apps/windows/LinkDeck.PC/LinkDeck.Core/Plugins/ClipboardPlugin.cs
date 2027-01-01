using System;
using System.Collections.Concurrent;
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
    public record ClipboardHistoryItem(string Text, DateTime Timestamp, bool IsFromRemote);

    /// <summary>
    /// Handles clipboard synchronization:
    /// - Get/send clipboard on demand
    /// - Optional two-way auto-sync with echo suppression
    /// - In-memory history buffer (last 30 text items)
    /// - Small image support (max 1 MB)
    /// </summary>
    public class ClipboardPlugin : IPlugin, IDisposable
    {
        public string Name => "clipboard";
        public string PacketTypePrefix => "linkdeck.clipboard.";

        private const int MaxHistory = 30;
        private readonly AppSettings _appSettings;
        private readonly ConnectionManager _connectionManager;
        private readonly FileTransferManager _fileTransferManager;

        private readonly ConcurrentQueue<ClipboardHistoryItem> _history = new();
        private string? _lastSentText;
        private string? _lastReceivedText;

        private System.Threading.Timer? _autoSyncTimer;

        public event Action<string>? ClipboardTextReceived;
        public event Action<Image>? ClipboardImageReceived;
        public event Action? HistoryChanged;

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
            // Keep clipboard changes responsive while avoiding a busy polling loop.
            _autoSyncTimer = new System.Threading.Timer(_ => CheckAutoSync(), null, 400, 400);
            return Task.CompletedTask;
        }

        public IReadOnlyList<ClipboardHistoryItem> GetHistory() => _history.Reverse().ToList();

        public async Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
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
            string? text = GetClipboardTextOnSta();
            if (!string.IsNullOrEmpty(text))
            {
                _lastSentText = text;
                var body = JsonSerializer.SerializeToElement(new { text, isImage = false });
                connection.Send(new Packet { Type = PacketTypes.ClipboardContent, Body = body });
                RecordHistory(text, isFromRemote: false);
            }
            else
            {
                var image = GetClipboardImageOnSta();
                if (image != null)
                {
                    await SendClipboardImageAsync(connection, image).ConfigureAwait(false);
                }
            }
        }

        private async Task SendClipboardImageAsync(DeviceConnection connection, Image image)
        {
            try
            {
                var ms = new MemoryStream();
                image.Save(ms, ImageFormat.Png);
                var length = ms.Length;

                if (length > 1048576) // 1 MB cap
                {
                    ms.Dispose();
                    FileLogger.Warning("ClipboardPlugin", $"Clipboard image exceeds 1 MB ({length} bytes). Skipping.");
                    return;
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
                connection.Send(new Packet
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
                    _lastReceivedText = text;
                    _lastSentText = text;
                    SetClipboardTextOnSta(text);
                    RecordHistory(text, isFromRemote: true);
                    ClipboardTextReceived?.Invoke(text);
                    FileLogger.Info("ClipboardPlugin", $"Received remote clipboard text ({text.Length} chars)");
                }
            }
            else
            {
                // Receive image payload
                if (packet.PayloadPort > 0 && packet.PayloadSize > 0 && packet.PayloadSize <= 1048576)
                {
                    string transferId = body.TryGetProperty("transferId", out var tid) ? tid.GetString() ?? "" : Guid.NewGuid().ToString("N");
                    string? downloadedFile = await _fileTransferManager.ReceivePayloadAsync(
                        transferId: transferId,
                        host: ((System.Net.IPEndPoint)connection.Socket.RemoteEndPoint!).Address.ToString(),
                        port: packet.PayloadPort,
                        fileName: "received_clipboard.png",
                        expectedBytes: packet.PayloadSize,
                        expectedChecksum: packet.PayloadChecksum,
                        peer: connection, packetType: PacketTypes.ClipboardContent
                    ).ConfigureAwait(false);

                    if (downloadedFile != null && File.Exists(downloadedFile))
                    {
                        try
                        {
                            using var img = Image.FromFile(downloadedFile);
                            var copy = new Bitmap(img);
                            SetClipboardImageOnSta(copy);
                            ClipboardImageReceived?.Invoke(copy);
                        }
                        catch (Exception ex)
                        {
                            FileLogger.Warning("ClipboardPlugin", $"Error setting clipboard image: {ex.Message}");
                        }
                    }
                }
            }
        }

        private void CheckAutoSync()
        {
            if (!_appSettings.Data.AutoClipboardSync) return;

            try
            {
                string? current = GetClipboardTextOnSta();
                if (current == _lastReceivedText)
                {
                    // Consume the echo marker once. Keeping it indefinitely prevents a later
                    // intentional copy of the same text from syncing back to Android.
                    _lastReceivedText = null;
                    return;
                }

                _lastReceivedText = null;
                if (!string.IsNullOrEmpty(current) && current != _lastSentText)
                {
                    _lastSentText = current;
                    RecordHistory(current, isFromRemote: false);

                    var body = JsonSerializer.SerializeToElement(new { text = current, isImage = false });
                    _connectionManager.Broadcast(new Packet { Type = PacketTypes.ClipboardContent, Body = body });
                    FileLogger.Debug("ClipboardPlugin", "Auto-synced PC clipboard text to paired devices");
                }
            }
            catch { }
        }

        private void RecordHistory(string text, bool isFromRemote)
        {
            _history.Enqueue(new ClipboardHistoryItem(text, DateTime.Now, isFromRemote));
            while (_history.Count > MaxHistory && _history.TryDequeue(out _)) { }
            HistoryChanged?.Invoke();
        }

        public void SendSpecificTextToDevice(string deviceId, string text)
        {
            _lastSentText = text;
            var body = JsonSerializer.SerializeToElement(new { text, isImage = false });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.ClipboardContent, Body = body });
            RecordHistory(text, isFromRemote: false);
        }

        public void RequestRemoteClipboard(string deviceId)
        {
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.ClipboardRequest, Body = JsonSerializer.SerializeToElement(new { }) });
        }

        private void SendHistoryToDevice(DeviceConnection connection)
        {
            var items = _history.Select(h => new { text = h.Text, timestamp = new DateTimeOffset(h.Timestamp).ToUnixTimeMilliseconds() });
            var body = JsonSerializer.SerializeToElement(new { items });
            connection.Send(new Packet { Type = PacketTypes.ClipboardHistory, Body = body });
        }

        // --- STA Thread Safe Clipboard Helpers ---

        private static string? GetClipboardTextOnSta()
        {
            string? result = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        result = Clipboard.GetText();
                    }
                }
                catch { }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(1000);
            return result;
        }

        private static bool SetClipboardTextOnSta(string text)
        {
            bool succeeded = false;
            string? lastError = null;
            var thread = new Thread(() =>
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    try
                    {
                        Clipboard.SetText(text, TextDataFormat.UnicodeText);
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
                    if (Clipboard.ContainsImage())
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

        private static void SetClipboardImageOnSta(Image image)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    Clipboard.SetImage(image);
                }
                catch { }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(1000);
        }

        public Task ShutdownAsync()
        {
            _autoSyncTimer?.Dispose();
            _autoSyncTimer = null;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            ShutdownAsync();
            GC.SuppressFinalize(this);
        }
    }
}
