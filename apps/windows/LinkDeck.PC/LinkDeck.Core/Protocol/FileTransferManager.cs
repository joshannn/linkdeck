using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    public record FileTransferProgress(
        string TransferId,
        string FileName,
        long BytesTransferred,
        long TotalBytes,
        bool IsComplete = false,
        string? Error = null
    );

    /// <summary>
    /// Manages high-volume payload transfers (files, screenshots, album art) over ephemeral TLS ports (17161-17260).
    /// </summary>
    public class FileTransferManager
    {
        private readonly TlsManager _tlsManager;
        private readonly string _receiveFolder;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTransfers = new();

        public FileTransferManager(TlsManager tlsManager, string receiveFolder)
        {
            _tlsManager = tlsManager ?? throw new ArgumentNullException(nameof(tlsManager));
            _receiveFolder = receiveFolder;

            if (!Directory.Exists(_receiveFolder))
            {
                Directory.CreateDirectory(_receiveFolder);
            }
        }

        /// <summary>
        /// Starts an ephemeral TLS server to stream data to a remote peer.
        /// Returns the allocated port and calculated SHA-256 checksum.
        /// </summary>
        public async Task<(int Port, string Checksum)> StartSendSessionAsync(
            string transferId,
            Stream sourceStream,
            long totalBytes,
            string fileName,
            DeviceConnection peer,
            string packetType,
            IProgress<FileTransferProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (!peer.Allows(packetType, true))
            {
                await sourceStream.DisposeAsync().ConfigureAwait(false);
                throw new UnauthorizedAccessException("Payload sending is disabled or the device disconnected");
            }
            string checksum = "";
            if (sourceStream.CanSeek)
            {
                long origPos = sourceStream.Position;
                checksum = Convert.ToHexString(await SHA256.HashDataAsync(sourceStream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
                sourceStream.Position = origPos;
            }

            TcpListener? listener = null;
            int chosenPort = 0;

            for (int port = Packet.FilePortMin; port <= Packet.FilePortMax; port++)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                    chosenPort = port;
                    break;
                }
                catch
                {
                    listener?.Stop();
                    listener = null;
                }
            }

            if (listener == null)
            {
                await sourceStream.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException($"No available ports in range {Packet.FilePortMin}-{Packet.FilePortMax}");
            }

            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeTransfers[transferId] = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await using (sourceStream)
                    using (listener)
                    {
                        FileLogger.Info("FileTransferManager", $"Waiting for peer to connect on port {chosenPort} for transfer {transferId}");
                        using var acceptTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        acceptTimeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

                        using var client = await listener.AcceptTcpClientAsync(acceptTimeoutCts.Token).ConfigureAwait(false);
                        using var sslStream = _tlsManager.CreateSslStream(client.GetStream(), false, peer.RemoteFingerprint);
                        await _tlsManager.AuthenticateAsServerAsync(sslStream, acceptTimeoutCts.Token).ConfigureAwait(false);

                        var buffer = new byte[32768];
                        long bytesSent = 0;

                        while (!cts.Token.IsCancellationRequested)
                        {
                            int read = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                            if (read == 0) break;

                            if (!peer.Allows(packetType, true)) throw new UnauthorizedAccessException("Transfer access ended");
                            await sslStream.WriteAsync(buffer.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                            bytesSent += read;

                            progress?.Report(new FileTransferProgress(transferId, fileName, bytesSent, totalBytes));
                        }

                        await sslStream.FlushAsync(cts.Token).ConfigureAwait(false);
                        FileLogger.Info("FileTransferManager", $"Transfer {transferId} sent successfully. Checksum: {checksum}");
                        progress?.Report(new FileTransferProgress(transferId, fileName, bytesSent, totalBytes, IsComplete: true));
                    }
                }
                catch (Exception ex)
                {
                    if (!cts.IsCancellationRequested)
                    {
                        FileLogger.Error("FileTransferManager", $"Send transfer {transferId} failed", ex);
                        progress?.Report(new FileTransferProgress(transferId, fileName, 0, totalBytes, Error: ex.Message));
                    }
                }
                finally
                {
                    _activeTransfers.TryRemove(transferId, out _);
                    cts.Dispose();
                }
            }, cts.Token);

            return (chosenPort, checksum);
        }

        /// <summary>
        /// Connects to a remote peer's payload port, receives data into a .part file, verifies checksum,
        /// and renames to the final target file.
        /// </summary>
        public async Task<string?> ReceivePayloadAsync(
            string transferId,
            string host,
            int port,
            string fileName,
            long expectedBytes,
            string expectedChecksum,
            DeviceConnection peer,
            string packetType,
            IProgress<FileTransferProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var sanitized = Path.GetFileName(fileName);
            foreach (var invalidChar in Path.GetInvalidFileNameChars())
            {
                sanitized = sanitized.Replace(invalidChar, '_');
            }

            var destPath = Path.Combine(_receiveFolder, sanitized);
            var partPath = Path.Combine(_receiveFolder, $"{sanitized}.part_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");

            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeTransfers[transferId] = cts;

            try
            {
                if (!peer.Allows(packetType, false)) return null;
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);

                using var sslStream = _tlsManager.CreateSslStream(tcpClient.GetStream(), false, peer.RemoteFingerprint);
                await _tlsManager.AuthenticateAsClientAsync(sslStream, host, cts.Token).ConfigureAwait(false);

                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 32768, true))
                {
                    var buffer = new byte[32768];
                    long bytesRead = 0;

                    while (!cts.Token.IsCancellationRequested)
                    {
                        int read = await sslStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                        if (read == 0) break;

                        if (!peer.Allows(packetType, false)) throw new UnauthorizedAccessException("Transfer access ended");
                        sha256.AppendData(buffer, 0, read);
                        await fileStream.WriteAsync(buffer.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                        bytesRead += read;

                        progress?.Report(new FileTransferProgress(transferId, sanitized, bytesRead, expectedBytes));
                    }
                }

                var calculatedHash = Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant();

                if (!string.IsNullOrEmpty(expectedChecksum) && !string.Equals(calculatedHash, expectedChecksum, StringComparison.OrdinalIgnoreCase))
                {
                    FileLogger.Error("FileTransferManager", $"Checksum mismatch for {sanitized}! Expected {expectedChecksum}, got {calculatedHash}");
                    if (File.Exists(partPath)) File.Delete(partPath);
                    progress?.Report(new FileTransferProgress(transferId, sanitized, 0, expectedBytes, Error: "Checksum verification failed"));
                    return null;
                }

                cts.Token.ThrowIfCancellationRequested();
                if (!peer.Allows(packetType, false)) throw new UnauthorizedAccessException("Transfer access ended");
                if (File.Exists(destPath))
                {
                    File.Delete(destPath);
                }

                File.Move(partPath, destPath);
                FileLogger.Info("FileTransferManager", $"File received and verified: {destPath}");
                progress?.Report(new FileTransferProgress(transferId, sanitized, expectedBytes, expectedBytes, IsComplete: true));
                return destPath;
            }
            catch (Exception ex)
            {
                FileLogger.Error("FileTransferManager", $"Receive transfer {transferId} failed", ex);
                if (File.Exists(partPath))
                {
                    try { File.Delete(partPath); } catch { }
                }
                progress?.Report(new FileTransferProgress(transferId, sanitized, 0, expectedBytes, Error: ex.Message));
                return null;
            }
            finally
            {
                _activeTransfers.TryRemove(transferId, out _);
                cts.Dispose();
            }
        }

        public void CancelTransfer(string transferId)
        {
            if (_activeTransfers.TryRemove(transferId, out var cts))
            {
                cts.Cancel();
                cts.Dispose();
            }
        }
    }
}
