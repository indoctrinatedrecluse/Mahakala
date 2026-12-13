[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $Run,
    [switch] $Test,
    [switch] $SkipTests,
    [switch] $SkipBuild,
    [switch] $Clean,
    [switch] $Restore,
    [switch] $Publish,
    [switch] $VerboseLog
)

$ErrorActionPreference = 'Stop'
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

function Write-Step([string]$Title) {
    Write-Host ""
    Write-Host "=== [$($stopwatch.Elapsed.ToString('mm\:ss'))] $Title ===" -ForegroundColor Cyan
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot 'Mahakala.slnx'
$project = Join-Path $repoRoot 'src/Mahakala.App/Mahakala.App.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'The .NET SDK was not found. Install the SDK required by this repository and ensure dotnet is on PATH.'
    exit 1
}

$dotnetVersion = (& dotnet --version).Trim()
Write-Host "Mahakala Build Script" -ForegroundColor Yellow
Write-Host "  Repository    : $repoRoot"
Write-Host "  Solution      : $solution"
Write-Host "  Configuration : $Configuration"
Write-Host "  .NET SDK      : $dotnetVersion"

$verbosity = if ($VerboseLog) { 'normal' } else { 'minimal' }

if ($Clean) {
    Write-Step "Cleaning solution ($Configuration)"
    & dotnet clean $solution -c $Configuration -v $verbosity
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ($Restore) {
    Write-Step "Restoring NuGet packages"
    & dotnet restore $solution -v $verbosity
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not $SkipBuild) {
    Write-Step "Building solution ($Configuration)"
    $buildArgs = @('build', $solution, '-c', $Configuration, '-v', $verbosity)
    if ($Restore) { $buildArgs += '--no-restore' }
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Host "Skipping build (-SkipBuild)." -ForegroundColor DarkGray
}

if ($Test -and -not $SkipTests) {
    Write-Step "Running test suite ($Configuration)"
    $testArgs = @('test', $solution, '-c', $Configuration, '-v', $verbosity)
    if (-not $SkipBuild) { $testArgs += '--no-build' }
    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} elseif ($SkipTests) {
    Write-Host "Skipping tests (-SkipTests)." -ForegroundColor DarkGray
}

if ($Publish) {
    Write-Step "Publishing Mahakala.App ($Configuration)"
    $publishDir = Join-Path $repoRoot "artifacts/publish/$Configuration"
    & dotnet publish $project -c $Configuration -o $publishDir -v $verbosity
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "Published output: $publishDir" -ForegroundColor Green
}

Write-Host ""
Write-Host "Done in $($stopwatch.Elapsed.ToString('mm\:ss\.fff'))." -ForegroundColor Green

if ($Run) {
    Write-Step "Launching Mahakala.App ($Configuration)"
    & dotnet run --no-build -c $Configuration --project $project
    exit $LASTEXITCODE
}
