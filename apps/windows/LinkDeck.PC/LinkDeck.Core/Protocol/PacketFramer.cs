using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    /// <summary>
    /// Handles framing of packets over a stream:
    /// - Reads newline-delimited (\n) UTF-8 JSON lines up to Packet.MaxPacketSize
    /// - Writes outgoing packets with trailing newline and flushes
    /// - Discards malformed or oversized lines without closing the underlying stream
    /// </summary>
    public class PacketFramer
    {
        private readonly Stream _stream;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly MemoryStream _lineBuffer = new(4096);
        private readonly byte[] _readBuffer = new byte[8192];
        private int _readBufferPos = 0;
        private int _readBufferCount = 0;

        public PacketFramer(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        /// <summary>
        /// Reads the next complete packet from the stream asynchronously.
        /// Returns null on end of stream (EOF).
        /// </summary>
        public async Task<Packet?> ReadPacketAsync(CancellationToken cancellationToken = default)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (_readBufferPos >= _readBufferCount)
                {
                    _readBufferCount = await _stream.ReadAsync(_readBuffer.AsMemory(0, _readBuffer.Length), cancellationToken).ConfigureAwait(false);
                    _readBufferPos = 0;
                    if (_readBufferCount == 0)
                    {
                        // End of stream
                        return null;
                    }
                }

                while (_readBufferPos < _readBufferCount)
                {
                    byte b = _readBuffer[_readBufferPos++];

                    if (b == (byte)'\n')
                    {
                        var lineBytes = _lineBuffer.ToArray();
                        _lineBuffer.SetLength(0);

                        if (lineBytes.Length == 0) continue; // Skip empty lines

                        if (lineBytes.Length > Packet.MaxPacketSize)
                        {
                            FileLogger.Warning("PacketFramer", $"Discarding oversized packet line: {lineBytes.Length} bytes");
                            continue;
                        }

                        var jsonString = Encoding.UTF8.GetString(lineBytes).Trim();
                        if (string.IsNullOrEmpty(jsonString)) continue;

                        var packet = Packet.FromJson(jsonString);
                        if (packet == null)
                        {
                            FileLogger.Warning("PacketFramer", $"Discarding malformed JSON packet: {jsonString.Substring(0, Math.Min(100, jsonString.Length))}");
                            continue;
                        }

                        return packet;
                    }
                    else if (b != (byte)'\r')
                    {
                        if (_lineBuffer.Length < Packet.MaxPacketSize + 1024)
                        {
                            _lineBuffer.WriteByte(b);
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Asynchronously serializes and writes a packet followed by a newline.
        /// Thread-safe via SemaphoreSlim.
        /// </summary>
        public async Task WritePacketAsync(Packet packet, CancellationToken cancellationToken = default)
        {
            var json = packet.ToJson() + "\n";
            var bytes = Encoding.UTF8.GetBytes(json);

            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
    }
}
