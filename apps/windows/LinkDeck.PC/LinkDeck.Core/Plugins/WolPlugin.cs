using System;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles Wake-on-LAN magic packet broadcasting and local MAC address queries.
    /// </summary>
    public class WolPlugin : IPlugin
    {
        public string Name => "wol";
        public string PacketTypePrefix => "linkdeck.wol.";

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (packet.Type == PacketTypes.WolSend)
            {
                if (packet.Body.TryGetProperty("macAddress", out var macProp))
                {
                    var mac = macProp.GetString();
                    if (!string.IsNullOrEmpty(mac))
                    {
                        SendMagicPacket(mac);
                    }
                }
            }
            return Task.CompletedTask;
        }

        public static void SendMagicPacket(string macAddress)
        {
            try
            {
                var cleanMac = Regex.Replace(macAddress, "[: -]", "");
                if (cleanMac.Length != 12)
                {
                    FileLogger.Warning("WolPlugin", $"Invalid MAC address format: {macAddress}");
                    return;
                }

                var macBytes = new byte[6];
                for (int i = 0; i < 6; i++)
                {
                    macBytes[i] = byte.Parse(cleanMac.Substring(i * 2, 2), NumberStyles.HexNumber);
                }

                // WoL packet: 6 bytes of 0xFF followed by 16 repetitions of the 6-byte MAC (102 bytes total)
                var packet = new byte[6 + (16 * 6)];
                for (int i = 0; i < 6; i++) packet[i] = 0xFF;
                for (int i = 0; i < 16; i++)
                {
                    Array.Copy(macBytes, 0, packet, 6 + (i * 6), 6);
                }

                using var client = new UdpClient();
                client.EnableBroadcast = true;
                client.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
                client.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 7));

                FileLogger.Info("WolPlugin", $"Broadcast WoL magic packet for MAC {macAddress}");
            }
            catch (Exception ex)
            {
                FileLogger.Error("WolPlugin", $"Failed to send WoL magic packet to {macAddress}", ex);
            }
        }

        public static string? GetLocalMacAddress()
        {
            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var iface in interfaces)
                {
                    if (iface.OperationalStatus == OperationalStatus.Up &&
                        iface.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    {
                        var mac = iface.GetPhysicalAddress().ToString();
                        if (!string.IsNullOrEmpty(mac) && mac.Length == 12)
                        {
                            return string.Join(":", Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)));
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
