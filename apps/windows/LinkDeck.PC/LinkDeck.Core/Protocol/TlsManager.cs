using System;
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    /// <summary>
    /// Manages TLS handshakes, certificate pinning, and mutual authentication for SslStream.
    /// </summary>
    public class TlsManager
    {
        private readonly X509Certificate2 _localCertificate;

        public X509Certificate2 LocalCertificate => _localCertificate;
        public string LocalCertificateFingerprint => CertificateManager.GetFingerprint(_localCertificate);

        public TlsManager(X509Certificate2 localCertificate)
        {
            _localCertificate = localCertificate ?? throw new ArgumentNullException(nameof(localCertificate));
        }

        /// <summary>
        /// Creates an SslStream configured with certificate pinning against expectedFingerprint.
        /// </summary>
        public SslStream CreateSslStream(Stream innerStream, bool leaveInnerStreamOpen = false, string? expectedFingerprint = null)
        {
            var sslStream = new SslStream(
                innerStream,
                leaveInnerStreamOpen,
                (sender, certificate, chain, sslPolicyErrors) =>
                {
                    if (certificate == null)
                    {
                        FileLogger.Warning("TlsManager", "Peer did not provide a certificate");
                        return false;
                    }

                    var x509 = new X509Certificate2(certificate);
                    var peerFingerprint = CertificateManager.GetFingerprint(x509);

                    if (!string.IsNullOrEmpty(expectedFingerprint))
                    {
                        if (!string.Equals(peerFingerprint, expectedFingerprint, StringComparison.OrdinalIgnoreCase))
                        {
                            FileLogger.Error("TlsManager", $"Certificate pinning failed! Expected {expectedFingerprint}, got {peerFingerprint}");
                            return false;
                        }
                    }
                    else
                    {
                        FileLogger.Debug("TlsManager", $"Unpinned TLS handshake with peer fingerprint: {peerFingerprint}");
                    }

                    return true;
                },
                (sender, targetHost, localCertificates, remoteCertificate, acceptableIssuers) => _localCertificate
            );

            return sslStream;
        }

        public async Task AuthenticateAsServerAsync(SslStream sslStream, CancellationToken cancellationToken = default)
        {
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificate = _localCertificate,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };

            await sslStream.AuthenticateAsServerAsync(options, cancellationToken).ConfigureAwait(false);
        }

        public async Task AuthenticateAsClientAsync(SslStream sslStream, string targetHost, CancellationToken cancellationToken = default)
        {
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = targetHost,
                ClientCertificates = new X509CertificateCollection { _localCertificate },
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };

            await sslStream.AuthenticateAsClientAsync(options, cancellationToken).ConfigureAwait(false);
        }

        public static string? GetRemoteCertificateFingerprint(SslStream sslStream)
        {
            try
            {
                if (sslStream.RemoteCertificate != null)
                {
                    var x509 = new X509Certificate2(sslStream.RemoteCertificate);
                    return CertificateManager.GetFingerprint(x509);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("TlsManager", "Failed to get remote certificate fingerprint", ex);
            }
            return null;
        }
    }
}
