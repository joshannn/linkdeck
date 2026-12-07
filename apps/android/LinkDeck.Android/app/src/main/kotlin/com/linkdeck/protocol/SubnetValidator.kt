package com.linkdeck.protocol

import com.linkdeck.util.Logger
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InterfaceAddress
import java.net.NetworkInterface

/**
 * Validates that incoming connections originate from the local subnet
 * and prevents connections from arbitrary public or foreign IP addresses.
 */
object SubnetValidator {

    /**
     * Checks if [remoteAddress] is within the same IPv4 subnet as any active local network interface.
     * Loopback addresses are excluded by default for security unless explicitly permitted in testing.
     */
    fun isLocalSubnet(remoteAddress: InetAddress, allowLoopback: Boolean = false): Boolean {
        if (remoteAddress !is Inet4Address) {
            return false // IPv4 only for LinkDeck subnet validation
        }

        if (remoteAddress.isLoopbackAddress) {
            return allowLoopback
        }

        try {
            val interfaces = NetworkInterface.getNetworkInterfaces() ?: return false
            for (iface in interfaces) {
                if (!iface.isUp) continue

                for (ifaceAddr in iface.interfaceAddresses) {
                    val address = ifaceAddr.address
                    if (address is Inet4Address && !address.isLoopbackAddress) {
                        if (isInSameSubnet(remoteAddress, address, ifaceAddr.networkPrefixLength.toInt())) {
                            return true
                        }
                    }
                }
            }
        } catch (e: Exception) {
            Logger.e("SubnetValidator", "Error checking local interfaces: ${e.message}", e)
        }
        return false
    }

    /**
     * Determines whether two IPv4 addresses share the same network prefix.
     */
    fun isInSameSubnet(ipA: Inet4Address, ipB: Inet4Address, prefixLength: Int): Boolean {
        if (prefixLength < 0 || prefixLength > 32) return false
        val intA = ipToInt(ipA)
        val intB = ipToInt(ipB)
        val mask = if (prefixLength == 0) 0 else (-1 shl (32 - prefixLength))
        return (intA and mask) == (intB and mask)
    }

    private fun ipToInt(ip: Inet4Address): Int {
        val bytes = ip.address
        return ((bytes[0].toInt() and 0xFF) shl 24) or
                ((bytes[1].toInt() and 0xFF) shl 16) or
                ((bytes[2].toInt() and 0xFF) shl 8) or
                (bytes[3].toInt() and 0xFF)
    }
}
