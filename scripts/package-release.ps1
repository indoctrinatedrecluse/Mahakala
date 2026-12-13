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

# Strip Release .pdb symbol files from packaged IDE & extensions to reduce download size
Get-ChildItem $appPublish -Filter '*.pdb' -Recurse -File | Remove-Item -Force -ErrorAction SilentlyContinue

# Prune unused LibVLC plugins/locales to keep cross-platform LibVLC lightweight (muted local MP4 playback only)
$libVlcWin = Join-Path $appPublish 'libvlc/win-x64'
if (Test-Path $libVlcWin) {
    foreach ($extraDir in @('lua', 'locale', 'hrtfs', 'sdk')) {
        $p = Join-Path $libVlcWin $extraDir
        if (Test-Path $p) { Remove-Item $p -Recurse -Force }
    }
    $pluginsDir = Join-Path $libVlcWin 'plugins'
    if (Test-Path $pluginsDir) {
        $dropCategories = @(
            'visualization', 'video_splitter', 'text_renderer', 'stream_out',
            'spu', 'services_discovery', 'mux', 'meta_engine', 'lua',
            'keystore', 'audio_output', 'audio_mixer', 'audio_filter', 'access_output'
        )
        foreach ($cat in $dropCategories) {
            $p = Join-Path $pluginsDir $cat
            if (Test-Path $p) { Remove-Item $p -Recurse -Force }
        }
        $keepFilter = @{
            'access' = @('libfilesystem_plugin.dll')
            'demux'  = @('libmp4_plugin.dll')
            'codec'  = @('libavcodec_plugin.dll', 'libh26x_plugin.dll', 'libhevc_plugin.dll', 'librawvideo_plugin.dll')
        }
        foreach ($kv in $keepFilter.GetEnumerator()) {
            $catDir = Join-Path $pluginsDir $kv.Key
            if (Test-Path $catDir) {
                Get-ChildItem $catDir -File | Where-Object { $_.Name -notin $kv.Value } | Remove-Item -Force
            }
        }
    }
}

$portableZip = Join-Path $distDir "Mahakala-v$Version-win-x64-portable.zip"
Write-Host "Creating portable archive: $portableZip"
Compress-Archive -Path "$appPublish\*" -DestinationPath $portableZip -Force

Copy-Item $portableZip -Destination $payloadZip -Force
try {
    $setupOut = Join-Path $distDir 'setup-out'
    Write-Host "Publishing single-file Setup installer..."
    dotnet publish $installerProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:Version=$Version -o $setupOut
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $setupExe = Join-Path $distDir "Mahakala-v$Version-win-x64-Setup.exe"
    Copy-Item (Join-Path $setupOut 'Mahakala.Setup.exe') -Destination $setupExe -Force
    Remove-Item $setupOut -Recurse -Force
}
finally {
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
}

Write-Host "Release artifacts ready in $distDir"
