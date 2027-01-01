using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles PC screenshot capture and serves the resulting image over ephemeral TLS to the phone.
    /// </summary>
    public class ScreenshotPlugin : IPlugin
    {
        public string Name => "screenshot";
        public string PacketTypePrefix => "linkdeck.screenshot.";

        private readonly FileTransferManager _fileTransferManager;

        public ScreenshotPlugin(FileTransferManager fileTransferManager)
        {
            _fileTransferManager = fileTransferManager ?? throw new ArgumentNullException(nameof(fileTransferManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (packet.Type == PacketTypes.ScreenshotRequest)
            {
                await CaptureAndServeScreenshotAsync(connection).ConfigureAwait(false);
            }
        }

        private async Task CaptureAndServeScreenshotAsync(DeviceConnection connection)
        {
            try
            {
                var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }

                var ms = new MemoryStream();
                // Save as JPEG with 85% quality
                var encoder = GetEncoder(ImageFormat.Jpeg);
                using var encoderParams = new EncoderParameters(1)
                {
                    Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L) }
                };

                if (encoder != null)
                {
                    bmp.Save(ms, encoder, encoderParams);
                }
                else
                {
                    bmp.Save(ms, ImageFormat.Jpeg);
                }

                var length = ms.Length;
                ms.Position = 0;

                string transferId = Guid.NewGuid().ToString("N");
                var (port, checksum) = await _fileTransferManager.StartSendSessionAsync(
                    transferId: transferId,
                    sourceStream: ms,
                    totalBytes: length,
                    fileName: "screenshot.jpg",
                    peer: connection, packetType: PacketTypes.ScreenshotResult
                ).ConfigureAwait(false);

                var body = JsonSerializer.SerializeToElement(new
                {
                    width = bounds.Width,
                    height = bounds.Height,
                    transferId
                });

                connection.Send(new Packet
                {
                    Type = PacketTypes.ScreenshotResult,
                    Body = body,
                    PayloadSize = length,
                    PayloadPort = port,
                    PayloadChecksum = checksum
                });

                FileLogger.Info("ScreenshotPlugin", $"Captured and served screenshot ({bounds.Width}x{bounds.Height}, {length} bytes)");
            }
            catch (Exception ex)
            {
                FileLogger.Error("ScreenshotPlugin", "Failed to capture or serve screenshot", ex);
            }
        }

        private static ImageCodecInfo? GetEncoder(ImageFormat format)
        {
            var codecs = ImageCodecInfo.GetImageDecoders();
            foreach (var codec in codecs)
            {
                if (codec.FormatID == format.Guid) return codec;
            }
            return null;
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
