using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    /// <summary>
    /// Manages generation, DPAPI-protected persistence, loading, and SHA-256 fingerprint
    /// calculation of the local device's RSA-2048 self-signed certificate.
    /// </summary>
    public class CertificateManager
    {
        private const string CertFileName = "certificate.pfx";
        private const string PfxPassword = "linkdeck_internal_storage_key";

        private readonly string _certFilePath;
        private X509Certificate2? _cachedCert;
        private readonly object _lock = new();

        public CertificateManager(string? customConfigDir = null)
        {
            var configDir = customConfigDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkDeck");
            if (!Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
            }
            _certFilePath = Path.Combine(configDir, CertFileName);
        }

        /// <summary>
        /// Computes the 64-character lowercase hex SHA-256 fingerprint of an X509Certificate2.
        /// </summary>
        public static string GetFingerprint(X509Certificate2 certificate)
        {
            var hash = SHA256.HashData(certificate.RawData);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// Retrieves the existing self-signed certificate from DPAPI storage or generates a new one.
        /// </summary>
        public X509Certificate2 GetOrCreateCertificate(string deviceId)
        {
            lock (_lock)
            {
                if (_cachedCert != null) return _cachedCert;

                if (File.Exists(_certFilePath))
                {
                    try
                    {
                        var encryptedBytes = File.ReadAllBytes(_certFilePath);
                        var pfxBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.CurrentUser);
                        var cert = new X509Certificate2(pfxBytes, PfxPassword, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
                        _cachedCert = cert;
                        FileLogger.Info("CertificateManager", $"Loaded existing TLS certificate: {GetFingerprint(cert)}");
                        return cert;
                    }
                    catch (Exception ex)
                    {
                        FileLogger.Warning("CertificateManager", "Failed to load existing DPAPI certificate, generating new one", ex);
                    }
                }

                // Generate new RSA 2048-bit self-signed certificate
                FileLogger.Info("CertificateManager", $"Generating new RSA-2048 self-signed certificate for device: {deviceId}");
                using var rsa = RSA.Create(2048);
                var req = new CertificateRequest(
                    $"CN=LinkDeck-{deviceId}",
                    rsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);

                req.CertificateExtensions.Add(
                    new X509BasicConstraintsExtension(false, false, 0, false));

                req.CertificateExtensions.Add(
                    new X509KeyUsageExtension(
                        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                        true));

                req.CertificateExtensions.Add(
                    new X509EnhancedKeyUsageExtension(
                        new OidCollection
                        {
                            new("1.3.6.1.5.5.7.3.1"), // Server auth
                            new("1.3.6.1.5.5.7.3.2")  // Client auth
                        },
                        false));

                var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
                var notAfter = DateTimeOffset.UtcNow.AddYears(10);

                using var generatedCert = req.CreateSelfSigned(notBefore, notAfter);
                var pfxData = generatedCert.Export(X509ContentType.Pfx, PfxPassword);

                try
                {
                    var encryptedData = ProtectedData.Protect(pfxData, null, DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(_certFilePath, encryptedData);
                }
                catch (Exception ex)
                {
                    FileLogger.Error("CertificateManager", "Failed to persist DPAPI protected certificate", ex);
                }

                var finalCert = new X509Certificate2(pfxData, PfxPassword, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
                _cachedCert = finalCert;
                FileLogger.Info("CertificateManager", $"New TLS certificate generated. Fingerprint: {GetFingerprint(finalCert)}");
                return finalCert;
            }
        }
    }
}
