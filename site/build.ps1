# Builds netui.dev into site/dist: publishes the islands (Site.Client), then generates every page.
#   pwsh site/build.ps1            build
#   pwsh site/build.ps1 -Serve     build, then serve on http://localhost:8080/
#   pwsh site/build.ps1 -Tsp       also publish samples/Tsp under /tsp/
param(
    [switch]$Serve,
    [int]$Port = 8080,
    [switch]$Tsp,
    [switch]$SkipClient
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

if (-not $SkipClient) {
    dotnet publish "$root/site/Site.Client" -c Release -p:NetWasmOptimization=Oz
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$generatorArgs = @('--out', "$root/site/dist")
if ($Tsp) {
    dotnet publish "$root/samples/Tsp" -c Release -p:NetWasmOptimization=Oz
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $generatorArgs += @('--tsp', "$root/samples/Tsp/bin/Release/net10.0-netwasm/publish")
}
if ($Serve) { $generatorArgs += @('--serve', "$Port") }

dotnet run --project "$root/site/Site.Generator" -c Release -- @generatorArgs
exit $LASTEXITCODE
