package com.linkdeck.protocol

import com.linkdeck.util.Logger
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.math.BigInteger
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.Signature
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone

/**
 * Manages RSA keypair and self-signed X.509 certificate generation, storage in PKCS12,
 * loading, and SHA-256 fingerprint calculation.
 * Self-contained without external crypto libraries, running on Android 8.0+ and standard JVM.
 */
class CertificateManager(
    private val storageDir: File
) {
    companion object {
        private const val KEY_ALIAS = "linkdeck_identity"
        private const val KEYSTORE_FILE = "linkdeck_keystore.p12"
        private val KEYSTORE_PASSWORD = "linkdeck_internal_storage_key".toCharArray()

        /**
         * Computes the lowercase 64-character hex SHA-256 fingerprint of an X509 certificate.
         */
        fun getFingerprint(certificate: X509Certificate): String {
            val digest = MessageDigest.getInstance("SHA-256")
            val hash = digest.digest(certificate.encoded)
            return hash.joinToString("") { "%02x".format(it) }
        }
    }

    private var cachedKeyPair: KeyPair? = null
    private var cachedCertificate: X509Certificate? = null

    /**
     * Retrieves or generates the device's TLS identity (key pair + certificate).
     */
    @Synchronized
    fun getOrCreateIdentity(deviceId: String): Pair<PrivateKey, X509Certificate> {
        val cert = cachedCertificate
        val keyPair = cachedKeyPair
        if (cert != null && keyPair != null) {
            return Pair(keyPair.private, cert)
        }

        val file = File(storageDir, KEYSTORE_FILE)
        if (file.exists()) {
            try {
                val ks = KeyStore.getInstance("PKCS12")
                FileInputStream(file).use { fis ->
                    ks.load(fis, KEYSTORE_PASSWORD)
                }
                val privateKey = ks.getKey(KEY_ALIAS, KEYSTORE_PASSWORD) as? PrivateKey
                val loadedCert = ks.getCertificate(KEY_ALIAS) as? X509Certificate
                if (privateKey != null && loadedCert != null) {
                    cachedKeyPair = KeyPair(loadedCert.publicKey, privateKey)
                    cachedCertificate = loadedCert
                    return Pair(privateKey, loadedCert)
                }
            } catch (e: Exception) {
                Logger.w("CertificateManager", "Failed to load existing PKCS12 keystore, regenerating: ${e.message}")
            }
        }

        // Generate new 2048-bit RSA key pair and self-signed certificate
        Logger.i("CertificateManager", "Generating new RSA-2048 self-signed certificate for device $deviceId")
        val kpg = KeyPairGenerator.getInstance("RSA")
        kpg.initialize(2048, SecureRandom())
        val newKeyPair = kpg.generateKeyPair()

        val newCert = generateSelfSignedCertificate(newKeyPair, "CN=LinkDeck-$deviceId")

        // Persist to PKCS12 file in private storage
        try {
            val ks = KeyStore.getInstance("PKCS12")
            ks.load(null, KEYSTORE_PASSWORD)
            ks.setKeyEntry(KEY_ALIAS, newKeyPair.private, KEYSTORE_PASSWORD, arrayOf(newCert))
            FileOutputStream(file).use { fos ->
                ks.store(fos, KEYSTORE_PASSWORD)
            }
        } catch (e: Exception) {
            Logger.e("CertificateManager", "Failed to persist PKCS12 keystore: ${e.message}", e)
        }

        cachedKeyPair = newKeyPair
        cachedCertificate = newCert
        return Pair(newKeyPair.private, newCert)
    }

    /**
     * Generates a self-signed X.509 v3 certificate for the given RSA key pair using standard ASN.1 DER.
     * Valid for 10 years.
     */
    private fun generateSelfSignedCertificate(keyPair: KeyPair, commonName: String): X509Certificate {
        val now = System.currentTimeMillis()
        val notBefore = Date(now - 86400000L) // 1 day in the past to prevent clock-skew issues
        val notAfter = Date(now + 10L * 365 * 86400000L) // 10 years

        val serial = BigInteger(64, SecureRandom()).abs()

        val tbsDer = buildTbsCertificate(serial, commonName, notBefore, notAfter, keyPair.public.encoded)

        // Sign TBS with SHA256withRSA
        val signer = Signature.getInstance("SHA256withRSA")
        signer.initSign(keyPair.private)
        signer.update(tbsDer)
        val signature = signer.sign()

        // Wrap into full X.509 Certificate DER
        val certDer = buildFullCertificate(tbsDer, signature)

        val certFactory = CertificateFactory.getInstance("X.509")
        return certFactory.generateCertificate(ByteArrayInputStream(certDer)) as X509Certificate
    }

    // --- Minimal ASN.1 DER Encoding Helpers ---

    private fun derLength(length: Int): ByteArray {
        return if (length < 128) {
            byteArrayOf(length.toByte())
        } else if (length < 256) {
            byteArrayOf(0x81.toByte(), length.toByte())
        } else {
            byteArrayOf(0x82.toByte(), (length shr 8).toByte(), (length and 0xFF).toByte())
        }
    }

    private fun derSequence(content: ByteArray): ByteArray {
        val out = ByteArrayOutputStream()
        out.write(0x30) // SEQUENCE tag
        out.write(derLength(content.size))
        out.write(content)
        return out.toByteArray()
    }

    private fun derInteger(value: BigInteger): ByteArray {
        val bytes = value.toByteArray()
        val out = ByteArrayOutputStream()
        out.write(0x02) // INTEGER tag
        out.write(derLength(bytes.size))
        out.write(bytes)
        return out.toByteArray()
    }

    // SHA256withRSA OID: 1.2.840.113549.1.1.11
    private val sha256WithRsaAlgorithmId = byteArrayOf(
        0x30, 0x0D,
        0x06, 0x09, 0x2A, 0x86.toByte(), 0x48, 0x86.toByte(), 0xF7.toByte(), 0x0D, 0x01, 0x01, 0x0B,
        0x05, 0x00
    )

    private fun derUtcTime(date: Date): ByteArray {
        val sdf = SimpleDateFormat("yyMMddHHmmss'Z'", Locale.US)
        sdf.timeZone = TimeZone.getTimeZone("UTC")
        val str = sdf.format(date).toByteArray(Charsets.US_ASCII)
        val out = ByteArrayOutputStream()
        out.write(0x17) // UTCTime tag
        out.write(derLength(str.size))
        out.write(str)
        return out.toByteArray()
    }

    private fun derName(commonName: String): ByteArray {
        // CN OID: 2.5.4.3
        val cnValue = commonName.removePrefix("CN=").toByteArray(Charsets.UTF_8)
        val attrValue = ByteArrayOutputStream().apply {
            write(0x0C) // UTF8String tag
            write(derLength(cnValue.size))
            write(cnValue)
        }.toByteArray()

        val attrTypeAndVal = ByteArrayOutputStream().apply {
            write(0x30)
            val oids = byteArrayOf(0x06, 0x03, 0x55, 0x04, 0x03) // OID 2.5.4.3
            write(derLength(oids.size + attrValue.size))
            write(oids)
            write(attrValue)
        }.toByteArray()

        val rdn = ByteArrayOutputStream().apply {
            write(0x31) // SET tag
            write(derLength(attrTypeAndVal.size))
            write(attrTypeAndVal)
        }.toByteArray()

        return derSequence(rdn)
    }

    private fun buildTbsCertificate(
        serial: BigInteger,
        subjectCn: String,
        notBefore: Date,
        notAfter: Date,
        subjectPublicKeyInfo: ByteArray
    ): ByteArray {
        val out = ByteArrayOutputStream()

        // Version: [0] EXPLICIT INTEGER 2 (v3)
        out.write(byteArrayOf(0xA0.toByte(), 0x03, 0x02, 0x01, 0x02))

        // Serial Number
        out.write(derInteger(serial))

        // Signature Algorithm Identifier
        out.write(sha256WithRsaAlgorithmId)

        // Issuer Name
        val nameDer = derName(subjectCn)
        out.write(nameDer)

        // Validity Sequence (notBefore, notAfter)
        val validityOut = ByteArrayOutputStream()
        validityOut.write(derUtcTime(notBefore))
        validityOut.write(derUtcTime(notAfter))
        out.write(derSequence(validityOut.toByteArray()))

        // Subject Name (same as issuer for self-signed)
        out.write(nameDer)

        // Subject Public Key Info (already DER-encoded from keyPair.public.encoded)
        out.write(subjectPublicKeyInfo)

        return derSequence(out.toByteArray())
    }

    private fun buildFullCertificate(tbsDer: ByteArray, signature: ByteArray): ByteArray {
        val out = ByteArrayOutputStream()
        out.write(tbsDer)
        out.write(sha256WithRsaAlgorithmId)

        // Signature BIT STRING (0 unused bits followed by signature bytes)
        val bitString = ByteArrayOutputStream().apply {
            write(0x03) // BIT STRING tag
            write(derLength(signature.size + 1))
            write(0x00) // 0 unused bits
            write(signature)
        }.toByteArray()
        out.write(bitString)

        return derSequence(out.toByteArray())
    }
}
