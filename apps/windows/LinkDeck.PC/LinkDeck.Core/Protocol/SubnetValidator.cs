using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    /// <summary>
    /// Validates that incoming connections originate strictly from the local IPv4 subnet,
    /// protecting the LinkDeck service from unauthorized external network access.
    /// </summary>
    public static class SubnetValidator
    {
        public static bool IsLocalSubnet(IPAddress remoteAddress, bool allowLoopback = false)
        {
            if (remoteAddress.IsIPv4MappedToIPv6)
            {
                remoteAddress = remoteAddress.MapToIPv4();
            }

            if (remoteAddress.AddressFamily != AddressFamily.InterNetwork)
            {
                return false; // IPv4 only
            }

            if (IPAddress.IsLoopback(remoteAddress))
            {
                return allowLoopback;
            }

            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var iface in interfaces)
                {
                    if (iface.OperationalStatus != OperationalStatus.Up)
                        continue;

                    var ipProps = iface.GetIPProperties();
                    foreach (var unicast in ipProps.UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(unicast.Address) &&
                            unicast.IPv4Mask != null)
                        {
                            if (IsInSameSubnet(remoteAddress, unicast.Address, unicast.IPv4Mask))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Error("SubnetValidator", "Error evaluating local network interfaces", ex);
            }

            return false;
        }

        public static bool IsInSameSubnet(IPAddress addressA, IPAddress addressB, IPAddress subnetMask)
        {
            var bytesA = addressA.GetAddressBytes();
            var bytesB = addressB.GetAddressBytes();
            var maskBytes = subnetMask.GetAddressBytes();

            if (bytesA.Length != 4 || bytesB.Length != 4 || maskBytes.Length != 4)
                return false;

            for (int i = 0; i < 4; i++)
            {
                if ((bytesA[i] & maskBytes[i]) != (bytesB[i] & maskBytes[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
