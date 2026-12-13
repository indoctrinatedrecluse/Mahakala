[CmdletBinding()]
param(
    [string] $Version = '0.1.0'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $repoRoot 'dist'
$portableRoot = Join-Path $distDir 'portable'
$appPublish = Join-Path $portableRoot 'Mahakala'
$installerProject = Join-Path $repoRoot 'src/Mahakala.Installer/Mahakala.Installer.csproj'
$payloadZip = Join-Path $repoRoot 'src/Mahakala.Installer/mahakala-payload.zip'

if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Path $appPublish -Force | Out-Null

Write-Host "Building solution (Release)..."
dotnet build (Join-Path $repoRoot 'Mahakala.slnx') -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Publishing Mahakala.App (win-x64 self-contained)..."
dotnet publish (Join-Path $repoRoot 'src/Mahakala.App/Mahakala.App.csproj') -c Release -r win-x64 --self-contained true -o $appPublish -p:Version=$Version
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$stagedExt = Join-Path $repoRoot 'src/Mahakala.App/bin/Release/net11.0/extensions'
if (Test-Path $stagedExt) {
    Copy-Item $stagedExt -Destination (Join-Path $appPublish 'extensions') -Recurse -Force
}
Copy-Item (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $appPublish 'LICENSE') -Force

$portableZip = Join-Path $distDir "Mahakala-v$Version-win-x64-portable.zip"
Write-Host "Creating portable archive: $portableZip"
Compress-Archive -Path "$appPublish\*" -DestinationPath $portableZip -Force

Copy-Item $portableZip -Destination $payloadZip -Force
try {
    $setupOut = Join-Path $distDir 'setup-out'
    Write-Host "Publishing single-file Setup installer..."
    dotnet publish $installerProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$Version -o $setupOut
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $setupExe = Join-Path $distDir "Mahakala-v$Version-win-x64-Setup.exe"
    Copy-Item (Join-Path $setupOut 'Mahakala.Setup.exe') -Destination $setupExe -Force
    Remove-Item $setupOut -Recurse -Force
}
finally {
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
}

Write-Host "Release artifacts ready in $distDir"
