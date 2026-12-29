# Builds netui.dev into site/dist: publishes the islands (Site.Client), then generates every page.
#   pwsh site/build.ps1            build
#   pwsh site/build.ps1 -Serve     build, then serve on http://localhost:8080/
#   pwsh site/build.ps1 -Tsp       also publish samples/Tsp under /tsp/
#   pwsh site/build.ps1 -KeptPages also publish samples/KeptPages under /kept-pages/
#   pwsh site/build.ps1 -Metro     also publish samples/Metro under /metro/
param(
    [switch]$Serve,
    [int]$Port = 8080,
    [switch]$Tsp,
    [switch]$KeptPages,
    [switch]$Metro,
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
if ($KeptPages) {
    dotnet publish "$root/samples/KeptPages" -c Release -p:NetWasmOptimization=Oz
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $generatorArgs += @('--kept-pages', "$root/samples/KeptPages/bin/Release/net10.0-netwasm/publish")
}
if ($Metro) {
    dotnet publish "$root/samples/Metro" -c Release -p:NetWasmOptimization=Oz
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $generatorArgs += @('--metro', "$root/samples/Metro/bin/Release/net10.0-netwasm/publish")
}
if ($Serve) { $generatorArgs += @('--serve', "$Port") }

dotnet run --project "$root/site/Site.Generator" -c Release -- @generatorArgs
exit $LASTEXITCODE
