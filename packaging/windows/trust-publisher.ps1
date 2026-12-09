param(
    [Parameter(Mandatory)] [string] $CertificatePath,
    [Parameter(Mandatory)] [ValidateSet('Install', 'Remove')] [string] $Action
)

$ErrorActionPreference = 'Stop'
try {
    $resolved = (Resolve-Path -LiteralPath $CertificatePath).Path
    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($resolved)
    if ($certificate.Subject -ne 'CN=LinkDeck Local Development') {
        throw "Unexpected LinkDeck publisher certificate subject '$($certificate.Subject)'."
    }

    $rootStore = [System.Security.Cryptography.X509Certificates.X509Store]::new(
        [System.Security.Cryptography.X509Certificates.StoreName]::Root,
        [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $rootStore.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        $matchingCertificates = $rootStore.Certificates.Find(
            [System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint,
            $certificate.Thumbprint, $false)
        if ($Action -eq 'Install' -and $matchingCertificates.Count -eq 0) {
            $rootStore.Add($certificate)
        } elseif ($Action -eq 'Remove') {
            foreach ($matchingCertificate in $matchingCertificates) {
                $rootStore.Remove($matchingCertificate)
            }
        }
    } finally {
        $rootStore.Close()
    }
} catch {
    Write-Error $_
    exit 1
}
