[CmdletBinding()]
param(
    [switch] $Run,
    [switch] $Test
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot 'Mahakala.slnx'
$project = Join-Path $repoRoot 'src/Mahakala.App/Mahakala.App.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'The .NET SDK was not found. Install the SDK required by this repository and ensure dotnet is on PATH.'
    exit 1
}

dotnet build $solution
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

if ($Test) {
    dotnet test --no-build $solution
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

if ($Run) {
    dotnet run --no-build --project $project
    exit $LASTEXITCODE
}
