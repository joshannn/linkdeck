$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$project = Join-Path $repoRoot 'apps\windows\LinkDeck.PC\LinkDeck.App\LinkDeck.App.csproj'
$buildId = [guid]::NewGuid().ToString('N')
$publishDir = Join-Path $PSScriptRoot "build-output-$buildId"
$buildOutputRoot = Join-Path $env:TEMP "LinkDeckInstallerBuildOutput-$buildId"
$scriptPath = Join-Path $PSScriptRoot 'LinkDeck.iss'
$outputDir = Join-Path $repoRoot 'distribution\releases'
$appVersion = '1.3.0'
$identityAppManifest = Join-Path $PSScriptRoot 'LinkDeck.App.manifest'

$dotnet = $null
$localSdkCandidate = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if ((Test-Path -LiteralPath $localSdkCandidate) -and (Test-Path (Join-Path (Split-Path -Parent $localSdkCandidate) 'sdk'))) {
    $dotnet = $localSdkCandidate
} else {
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
}
if (-not $dotnet) { throw 'The .NET SDK executable was not found.' }

& $dotnet publish $project --configuration Release --runtime win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    "-p:ApplicationManifest=$identityAppManifest" `
    -p:IncludeSourceRevisionInInformationalVersion=false `
    "-p:BaseOutputPath=$buildOutputRoot\" "--output=$publishDir"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
if ((Get-Item (Join-Path $publishDir 'LinkDeck.App.exe')).VersionInfo.ProductVersion -ne $appVersion) {
    throw 'Windows application version does not match the installer version.'
}

# Windows notification access requires a signed sparse identity package with the
# userNotificationListener capability. The user's explicit Windows permission
# is still requested from LinkDeck after installation.
$signingCert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq 'CN=LinkDeck Local Development' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1
if (-not $signingCert) {
    throw 'A LinkDeck development signing certificate is required. Run packaging\windows\create-dev-publisher-cert.ps1, then rerun this script.'
}

$kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$kitVersion = Get-ChildItem -LiteralPath $kitsRoot -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1
if (-not $kitVersion) { throw 'Windows SDK tools were not found.' }
$sdkToolDir = Join-Path $kitVersion.FullName 'x64'
$makeAppx = Join-Path $sdkToolDir 'makeappx.exe'
$signTool = Join-Path $sdkToolDir 'signtool.exe'
$manifestTool = Join-Path $sdkToolDir 'mt.exe'
foreach ($toolPath in @($makeAppx, $signTool)) {
    if (-not (Test-Path -LiteralPath $toolPath)) { throw "Required Windows SDK tool was not found: $toolPath" }
}

$packageLayout = Join-Path $env:TEMP ("LinkDeckIdentityPackage-" + [guid]::NewGuid().ToString('N'))
$packageAssets = Join-Path $packageLayout 'Assets'
New-Item -ItemType Directory -Path $packageAssets -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'sparse\AppxManifest.xml') -Destination (Join-Path $packageLayout 'AppxManifest.xml')

Add-Type -AssemblyName System.Drawing
$trayIconPath = Join-Path $repoRoot 'apps\windows\LinkDeck.PC\LinkDeck.App\Resources\linkdeck.ico'
$trayIcon = [System.Drawing.Icon]::ExtractAssociatedIcon($trayIconPath)
try {
    foreach ($asset in @(@{ Name = 'Square44x44Logo.png'; Size = 44 }, @{ Name = 'Square150x150Logo.png'; Size = 150 }, @{ Name = 'StoreLogo.png'; Size = 50 })) {
        $bitmap = [System.Drawing.Bitmap]::new($asset.Size, $asset.Size)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([System.Drawing.Color]::Transparent)
            $graphics.DrawIcon($trayIcon, [System.Drawing.Rectangle]::new(0, 0, $asset.Size, $asset.Size))
            $bitmap.Save((Join-Path $packageAssets $asset.Name), [System.Drawing.Imaging.ImageFormat]::Png)
        } finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
} finally {
    $trayIcon.Dispose()
}

$identityMsix = Join-Path $publishDir 'LinkDeck.Identity.msix'
& $makeAppx pack /o /d $packageLayout /nv /p $identityMsix
if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed with exit code $LASTEXITCODE" }
& $signTool sign /fd SHA256 /sha1 $signingCert.Thumbprint /v $identityMsix
if ($LASTEXITCODE -ne 0) { throw "Signing the identity package failed with exit code $LASTEXITCODE" }

$publisherCertPath = Join-Path $publishDir 'LinkDeck.Publisher.cer'
Export-Certificate -Cert $signingCert -FilePath $publisherCertPath -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'register-sparse.ps1') -Destination (Join-Path $publishDir 'register-sparse.ps1') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'unregister-sparse.ps1') -Destination (Join-Path $publishDir 'unregister-sparse.ps1') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'trust-publisher.ps1') -Destination (Join-Path $publishDir 'trust-publisher.ps1') -Force
$publishAssets = Join-Path $publishDir 'Assets'
New-Item -ItemType Directory -Path $publishAssets -Force | Out-Null
Copy-Item -Path (Join-Path $packageAssets '*') -Destination $publishAssets -Recurse -Force

$compilerCandidates = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }

if (-not $compilerCandidates) {
    throw "The Windows app was published, but Inno Setup ISCC.exe is not installed. Install Inno Setup 7 and rerun this script to compile distribution\releases\LinkDeck-Setup-$appVersion.exe."
}

New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$compiler = @($compilerCandidates)[0]
$compile = Start-Process -FilePath $compiler -ArgumentList @("/DBuildId=$buildId", ('"' + $scriptPath + '"')) -WindowStyle Hidden -Wait -PassThru
if ($compile.ExitCode -ne 0) { throw "Inno Setup compilation failed with exit code $($compile.ExitCode)" }

$setup = Join-Path $outputDir "LinkDeck-Setup-$appVersion.exe"
if (-not (Test-Path -LiteralPath $setup)) { throw "Installer output was not created: $setup" }
Get-Item -LiteralPath $setup | Select-Object FullName, Length, LastWriteTime
Write-Output "Identity package: $identityMsix"
Write-Output "Publisher certificate thumbprint: $($signingCert.Thumbprint)"
