using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    public record FileBrowseEntry(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("isDirectory")] bool IsDirectory,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("modifiedMs")] long ModifiedMs,
        [property: JsonPropertyName("relativePath")] string RelativePath);

    /// <summary>
    /// Handles secure bi-directional file transfers and folder browsing:
    /// - Receives incoming files into the configured Downloads/LinkDeck folder
    /// - Exposes explicitly shared PC folders for remote browsing and download
    /// - Prevents path traversal and unauthorized directory access
    /// </summary>
    public class FilePlugin : IPlugin
    {
        public string Name => "file";
        public string PacketTypePrefix => "linkdeck.file.";

        private readonly AppSettings _appSettings;
        private readonly ConnectionManager _connectionManager;
        private readonly FileTransferManager _fileTransferManager;

        public event Action<string, string>? FileReceived; // fileName, filePath

        public FilePlugin(
            AppSettings appSettings,
            ConnectionManager connectionManager,
            FileTransferManager fileTransferManager)
        {
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _fileTransferManager = fileTransferManager ?? throw new ArgumentNullException(nameof(fileTransferManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.FileSend:
                    await ReceiveIncomingFileAsync(connection, packet).ConfigureAwait(false);
                    break;

                case PacketTypes.FileBrowseRequest:
                    HandleBrowseRequest(connection, packet);
                    break;

                case PacketTypes.FileBrowseDownload:
                    await HandleBrowseDownloadAsync(connection, packet).ConfigureAwait(false);
                    break;
            }
        }

        private async Task ReceiveIncomingFileAsync(DeviceConnection connection, Packet packet)
        {
            var body = packet.Body;
            string fileName = body.TryGetProperty("filename", out var fP) ? fP.GetString() ?? "file.bin" : "file.bin";
            long size = packet.PayloadSize;

            if (size > _appSettings.Data.MaxFileSizeBytes)
            {
                FileLogger.Warning("FilePlugin", $"Incoming file {fileName} ({size} bytes) exceeds limit of {_appSettings.Data.MaxFileSizeBytes}. Rejecting.");
                return;
            }

            var remoteIp = connection.RemoteEndpoint.Address.ToString();
            string transferId = Guid.NewGuid().ToString("N");

            FileLogger.Info("FilePlugin", $"Receiving file {fileName} ({size} bytes) from {connection.RemoteDeviceId}");

            string? savedPath = await _fileTransferManager.ReceivePayloadAsync(
                transferId: transferId,
                host: remoteIp,
                port: packet.PayloadPort,
                fileName: fileName,
                expectedBytes: size,
                expectedChecksum: packet.PayloadChecksum,
                peer: connection, packetType: PacketTypes.FileSend
            ).ConfigureAwait(false);

            if (savedPath != null)
            {
                FileReceived?.Invoke(fileName, savedPath);
                connection.Send(new Packet
                {
                    Type = PacketTypes.FileReceived,
                    Body = JsonSerializer.SerializeToElement(new { filename = fileName, path = savedPath, status = "ok" })
                });
            }
        }

        private void HandleBrowseRequest(DeviceConnection connection, Packet packet)
        {
            string reqPath = packet.Body.TryGetProperty("path", out var pP) ? pP.GetString() ?? "/" : "/";
            var entries = new List<FileBrowseEntry>();
            string? error = null;

            if (reqPath == "/" || string.IsNullOrEmpty(reqPath))
            {
                // Root listing: list the user's explicitly shared folders
                var folders = _appSettings.Data.SharedFolders ?? new List<string>();
                for (int idx = 0; idx < folders.Count; idx++)
                {
                    string folder = folders[idx];
                    try
                    {
                        var dirInfo = new DirectoryInfo(folder);
                        if (!dirInfo.Exists || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        entries.Add(new FileBrowseEntry(
                            Name: dirInfo.Name,
                            IsDirectory: true,
                            Size: 0,
                            ModifiedMs: new DateTimeOffset(dirInfo.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                            RelativePath: $"/{idx}"
                        ));
                    }
                    catch (Exception ex)
                    {
                        FileLogger.Warning("FilePlugin", $"Shared folder is unavailable ({folder}): {ex.Message}");
                    }
                }

                if (entries.Count == 0)
                    error = "No accessible shared folders are configured in LinkDeck PC Settings.";
            }
            else
            {
                // Subdirectory listing: validate against shared roots to prevent path traversal
                var targetDir = ResolveSafeDirectory(reqPath);
                if (targetDir != null && targetDir.Exists)
                {
                    try
                    {
                        foreach (var subDir in targetDir.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            if ((subDir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            entries.Add(new FileBrowseEntry(
                                Name: subDir.Name,
                                IsDirectory: true,
                                Size: 0,
                                ModifiedMs: new DateTimeOffset(subDir.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                                RelativePath: $"{reqPath.TrimEnd('/')}/{subDir.Name}"
                            ));
                        }

                        foreach (var file in targetDir.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            entries.Add(new FileBrowseEntry(
                                Name: file.Name,
                                IsDirectory: false,
                                Size: file.Length,
                                ModifiedMs: new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                                RelativePath: $"{reqPath.TrimEnd('/')}/{file.Name}"
                            ));
                        }
                    }
                    catch (Exception ex)
                    {
                        error = $"Could not list this folder: {ex.Message}";
                        FileLogger.Warning("FilePlugin", $"Error listing directory {reqPath}: {ex.Message}");
                    }
                }
                else
                {
                    error = "This folder is unavailable or outside the configured shared folders.";
                }
            }

            var body = JsonSerializer.SerializeToElement(new { path = reqPath, entries, error });
            connection.Send(new Packet { Type = PacketTypes.FileBrowseList, Body = body });
        }

        private async Task HandleBrowseDownloadAsync(DeviceConnection connection, Packet packet)
        {
            string reqPath = packet.Body.TryGetProperty("path", out var pP) ? pP.GetString() ?? "" : "";
            var file = ResolveSafeFile(reqPath);

            if (file == null || !file.Exists)
            {
                FileLogger.Warning("FilePlugin", $"Download request for unauthorized or non-existent file: {reqPath}");
                return;
            }

            string transferId = Guid.NewGuid().ToString("N");
            var fileStream = file.OpenRead();

            var (port, checksum) = await _fileTransferManager.StartSendSessionAsync(
                transferId: transferId,
                sourceStream: fileStream,
                totalBytes: file.Length,
                fileName: file.Name,
                peer: connection, packetType: PacketTypes.FileSend
            ).ConfigureAwait(false);

            var body = JsonSerializer.SerializeToElement(new
            {
                filename = file.Name,
                size = file.Length,
                mimeType = "application/octet-stream"
            });

            connection.Send(new Packet
            {
                Type = PacketTypes.FileSend,
                Body = body,
                PayloadSize = file.Length,
                PayloadPort = port,
                PayloadChecksum = checksum
            });
        }

        public async Task SendFileToPhoneAsync(string deviceId, string filePath)
        {
            var file = new FileInfo(filePath);
            if (!file.Exists) return;

            var conn = _connectionManager.GetActiveConnections().TryGetValue(deviceId, out var c) ? c : null;
            if (conn == null) return;

            string transferId = Guid.NewGuid().ToString("N");
            var fileStream = file.OpenRead();

            var (port, checksum) = await _fileTransferManager.StartSendSessionAsync(
                transferId: transferId,
                sourceStream: fileStream,
                totalBytes: file.Length,
                fileName: file.Name,
                peer: conn, packetType: PacketTypes.FileSend
            ).ConfigureAwait(false);

            var body = JsonSerializer.SerializeToElement(new
            {
                filename = file.Name,
                size = file.Length,
                mimeType = "application/octet-stream"
            });

            conn.Send(new Packet
            {
                Type = PacketTypes.FileSend,
                Body = body,
                PayloadSize = file.Length,
                PayloadPort = port,
                PayloadChecksum = checksum
            });
        }

        private DirectoryInfo? ResolveSafeDirectory(string virtualPath)
        {
            return TryResolveSharedPath(virtualPath, out _, out var fullPath)
                ? new DirectoryInfo(fullPath)
                : null;
        }

        private FileInfo? ResolveSafeFile(string virtualPath)
        {
            var parts = virtualPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            return TryResolveSharedPath(virtualPath, out _, out var fullPath)
                ? new FileInfo(fullPath)
                : null;
        }

        private bool TryResolveSharedPath(string virtualPath, out string rootPath, out string fullPath) =>
            TryResolveSharedPath(_appSettings.Data.SharedFolders ?? new List<string>(), virtualPath, out rootPath, out fullPath);

        internal static bool TryResolveSharedPath(IReadOnlyList<string> folders, string virtualPath,
            out string rootPath, out string fullPath)
        {
            rootPath = "";
            fullPath = "";
            var parts = virtualPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !int.TryParse(parts[0], out int rootIdx) || rootIdx < 0 || rootIdx >= folders.Count)
                return false;

            try
            {
                rootPath = Path.GetFullPath(folders[rootIdx]);
                fullPath = rootPath;
                if (!Directory.Exists(rootPath) || File.GetAttributes(rootPath).HasFlag(FileAttributes.ReparsePoint))
                    return false;
                foreach (var segment in parts.Skip(1))
                {
                    if (segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') ||
                        segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
                    fullPath = Path.Combine(fullPath, segment);
                    if (!Path.Exists(fullPath) || File.GetAttributes(fullPath).HasFlag(FileAttributes.ReparsePoint))
                        return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("FilePlugin", $"Invalid shared path '{virtualPath}': {ex.Message}");
                return false;
            }
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
