package com.linkdeck.protocol

import com.linkdeck.util.Logger
import java.net.InetAddress
import java.net.Socket
import java.security.KeyStore
import java.security.Principal
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.KeyManager
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManager
import javax.net.ssl.X509KeyManager
import javax.net.ssl.X509TrustManager

/**
 * Creates SSLSocket and SSLServerSocket instances configured for LinkDeck:
 * - Minimum TLS 1.2
 * - In-memory custom KeyManager presenting our self-signed certificate
 * - Custom TrustManager supporting certificate pinning (or trust-on-first-use for pairing)
 */
class TlsSocketFactory(
    private val privateKey: PrivateKey,
    val localCertificate: X509Certificate
) {
    /**
     * Creates an SSLContext configured with our local identity and a TrustManager that validates
     * peer certificates against [expectedFingerprint]. If null, any certificate is accepted for pairing negotiation.
     */
    fun createSslContext(expectedFingerprint: String? = null): SSLContext {
        val keyManager = object : X509KeyManager {
            override fun getClientAliases(keyType: String?, issuers: Array<out Principal>?): Array<String> = arrayOf("linkdeck")
            override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, socket: Socket?): String = "linkdeck"
            override fun getServerAliases(keyType: String?, issuers: Array<out Principal>?): Array<String> = arrayOf("linkdeck")
            override fun chooseServerAlias(keyType: String?, issuers: Array<out Principal>?, socket: Socket?): String = "linkdeck"
            override fun getCertificateChain(alias: String?): Array<X509Certificate> = arrayOf(localCertificate)
            override fun getPrivateKey(alias: String?): PrivateKey = privateKey
        }

        val trustManager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                validateChain(chain)
            }

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                validateChain(chain)
            }

            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

            private fun validateChain(chain: Array<out X509Certificate>?) {
                if (chain.isNullOrEmpty()) {
                    throw CertificateException("Empty certificate chain presented by peer")
                }
                val peerCert = chain[0]
                val peerFingerprint = CertificateManager.getFingerprint(peerCert)

                if (expectedFingerprint != null) {
                    if (!peerFingerprint.equals(expectedFingerprint, ignoreCase = true)) {
                        Logger.e("TlsSocketFactory", "Certificate pinning mismatch! Expected $expectedFingerprint, got $peerFingerprint")
                        throw CertificateException("Certificate pinning check failed. Remote fingerprint mismatch.")
                    }
                } else {
                    Logger.d("TlsSocketFactory", "No expected fingerprint specified (pairing handshake). Peer cert: $peerFingerprint")
                }
            }
        }

        val sslContext = SSLContext.getInstance("TLSv1.2")
        sslContext.init(arrayOf<KeyManager>(keyManager), arrayOf<TrustManager>(trustManager), SecureRandom())
        return sslContext
    }

    /**
     * Connects an outgoing SSLSocket to [host]:[port].
     */
    fun createClientSocket(host: String, port: Int, expectedFingerprint: String? = null, timeoutMs: Int = 10000): SSLSocket {
        val context = createSslContext(expectedFingerprint)
        val socket = context.socketFactory.createSocket() as SSLSocket
        socket.connect(java.net.InetSocketAddress(host, port), timeoutMs)
        socket.soTimeout = 0 // Heartbeat handles idle timeouts
        socket.enabledProtocols = arrayOf("TLSv1.2", "TLSv1.3").filter { proto ->
            socket.supportedProtocols.contains(proto)
        }.toTypedArray()
        socket.startHandshake()
        return socket
    }

    /**
     * Creates an SSLServerSocket listening on [port] (or 0 for random available port).
     */
    fun createServerSocket(port: Int = 0, bindAddress: InetAddress? = null, expectedFingerprint: String? = null): SSLServerSocket {
        val context = createSslContext(expectedFingerprint)
        val serverSocket = if (bindAddress != null) {
            context.serverSocketFactory.createServerSocket(port, 50, bindAddress) as SSLServerSocket
        } else {
            context.serverSocketFactory.createServerSocket(port, 50) as SSLServerSocket
        }
        serverSocket.enabledProtocols = arrayOf("TLSv1.2", "TLSv1.3").filter { proto ->
            serverSocket.supportedProtocols.contains(proto)
        }.toTypedArray()
        serverSocket.needClientAuth = true // Mutual TLS
        return serverSocket
    }

    companion object {
        /**
         * Extracts the peer's X509Certificate from an established SSLSocket session.
         */
        fun getPeerCertificate(socket: SSLSocket): X509Certificate? {
            return try {
                val certs = socket.session.peerCertificates
                if (certs.isNotEmpty() && certs[0] is X509Certificate) {
                    certs[0] as X509Certificate
                } else null
            } catch (e: Exception) {
                Logger.w("TlsSocketFactory", "Failed to retrieve peer certificate: ${e.message}")
                null
            }
        }
    }
}
