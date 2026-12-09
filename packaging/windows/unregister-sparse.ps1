param(
    [Parameter(Mandatory)] [string] $PackageName,
    [Parameter(Mandatory)] [string] $CertificatePath
)

$ErrorActionPreference = 'Continue'
Get-AppxPackage -Name $PackageName | Remove-AppxPackage -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $CertificatePath) {
    try {
        $trustScript = Join-Path $PSScriptRoot 'trust-publisher.ps1'
        $elevatedArgs = @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$trustScript`"",
            '-CertificatePath', "`"$CertificatePath`"", '-Action', 'Remove'
        )
        Start-Process -FilePath (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') `
            -ArgumentList $elevatedArgs -Verb RunAs -WindowStyle Hidden -Wait | Out-Null
    } catch { }
}
