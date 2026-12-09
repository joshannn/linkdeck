$ErrorActionPreference = 'Stop'
$subject = 'CN=LinkDeck Local Development'
$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if (-not $cert) {
    $cert = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $subject `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -KeyAlgorithm RSA `
        -KeyLength 3072 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(5)
}

$publishDir = Join-Path $PSScriptRoot 'publish'
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
$publicCertPath = Join-Path $publishDir 'LinkDeck.Publisher.cer'
Export-Certificate -Cert $cert -FilePath $publicCertPath -Force | Out-Null
Write-Output "Publisher certificate thumbprint: $($cert.Thumbprint)"
Write-Output "Public certificate: $publicCertPath"
Write-Output 'The private signing key stays in the current-user certificate store and must not be shared.'
