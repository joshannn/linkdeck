$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$project = Join-Path $repoRoot 'apps\windows\LinkDeck.PC\LinkDeck.App\LinkDeck.App.csproj'
$publishDir = Join-Path $PSScriptRoot 'publish'
$buildOutputRoot = Join-Path $env:TEMP 'LinkDeckInstallerBuildOutput'
$scriptPath = Join-Path $PSScriptRoot 'LinkDeck.iss'
$outputDir = Join-Path $repoRoot 'distribution\releases'
$appVersion = '1.1.0'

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
    -p:BaseOutputPath=$buildOutputRoot\ "--output=$publishDir"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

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
$compile = Start-Process -FilePath $compiler -ArgumentList @('"' + $scriptPath + '"') -WindowStyle Hidden -Wait -PassThru
if ($compile.ExitCode -ne 0) { throw "Inno Setup compilation failed with exit code $($compile.ExitCode)" }

$setup = Join-Path $outputDir "LinkDeck-Setup-$appVersion.exe"
if (-not (Test-Path -LiteralPath $setup)) { throw "Installer output was not created: $setup" }
Get-Item -LiteralPath $setup | Select-Object FullName, Length, LastWriteTime
