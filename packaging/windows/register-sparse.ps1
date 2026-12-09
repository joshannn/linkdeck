param(
    [Parameter(Mandatory)] [string] $MsixPath,
    [Parameter(Mandatory)] [string] $ExternalLocation,
    [Parameter(Mandatory)] [string] $CertificatePath
)

$ErrorActionPreference = 'Stop'
$registrationLog = Join-Path $env:TEMP 'LinkDeckNotificationRegistration.log'
function Write-RegistrationLog([string] $Message) {
    Add-Content -LiteralPath $registrationLog -Value "$(Get-Date -Format o) $Message"
}

try {
    Write-RegistrationLog "Starting sparse identity registration. ExternalLocation=$ExternalLocation"
    $resolvedCert = (Resolve-Path -LiteralPath $CertificatePath).Path
    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($resolvedCert)
    if ($certificate.Subject -ne 'CN=LinkDeck Local Development') {
        throw "Unexpected LinkDeck publisher certificate subject '$($certificate.Subject)'."
    }
    $rootStore = [System.Security.Cryptography.X509Certificates.X509Store]::new(
        [System.Security.Cryptography.X509Certificates.StoreName]::Root,
        [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $rootStore.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    try {
        $alreadyTrusted = $rootStore.Certificates.Find(
            [System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint,
            $certificate.Thumbprint, $false).Count -gt 0
    } finally {
        $rootStore.Close()
    }
    Write-RegistrationLog "Publisher certificate present in machine root: $alreadyTrusted"
    if (-not $alreadyTrusted) {
        $trustScript = Join-Path $PSScriptRoot 'trust-publisher.ps1'
        $elevatedArgs = @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$trustScript`"",
            '-CertificatePath', "`"$resolvedCert`"", '-Action', 'Install'
        )
        $trustProcess = Start-Process -FilePath (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') `
            -ArgumentList $elevatedArgs -Verb RunAs -WindowStyle Hidden -Wait -PassThru
        Write-RegistrationLog "Elevated publisher trust helper exit code: $($trustProcess.ExitCode)"
        if ($trustProcess.ExitCode -ne 0) { throw "Trusted Root installation failed with exit code $($trustProcess.ExitCode)." }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $MsixPath).Path)
    try {
        $manifestEntry = $archive.GetEntry('AppxManifest.xml')
        if (-not $manifestEntry) { throw 'The identity package is missing AppxManifest.xml.' }
        $reader = [System.IO.StreamReader]::new($manifestEntry.Open())
        try { [xml]$packageManifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally {
        $archive.Dispose()
    }
    $identity = $packageManifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Identity']")
    if (-not $identity) { throw 'The identity package manifest has no Identity element.' }
    $packageName = $identity.GetAttribute('Name')
    $packageVersion = [version]$identity.GetAttribute('Version')
    $installed = Get-AppxPackage -Name $packageName | Where-Object {
        $_.Version -eq $packageVersion -and $_.Publisher -eq $identity.GetAttribute('Publisher') -and
        $_.InstallLocation -eq $ExternalLocation
    } | Select-Object -First 1
    if ($installed) {
        Write-RegistrationLog "Matching sparse package already registered: $($installed.PackageFullName)"
    } else {
        Write-RegistrationLog "Registering sparse package $packageName $packageVersion"
        Add-AppxPackage -Path $MsixPath -ExternalLocation $ExternalLocation -ErrorAction Stop
    }
    Write-RegistrationLog 'Sparse identity registration completed successfully.'
} catch {
    Write-RegistrationLog "Registration failed: $($_.Exception.ToString())"
    Write-Error $_
    exit 1
}
