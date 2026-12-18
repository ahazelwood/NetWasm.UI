#!/usr/bin/env bash
# Publishes and builds every sample the E2E fixtures serve, the way the fixtures would (see AppServerFixture.cs), so
# that `E2E_PREPUBLISHED=1 dotnet test tests/NetWasm.UI.E2E` starts the servers without building. CI runs this once and
# gives the output to each browser's job. Run from the repository root.
set -euo pipefail

# Like the dev server without watch: no MSBuild nodes or compiler server left running.
export MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_USE_MSBUILD_SERVER=0 UseSharedCompilation=false

# The dev server's publish (Publisher.cs): Debug, NetWasmOptimization O0.
for sample in Counter Widgets Fetch Interop Primitives Routing Workers Tsp; do
  dotnet publish "samples/$sample" -c Debug -p:NetWasmOptimization=O0 -nologo -v q -clp:NoSummary
done

# SsrServerFixture runs the ASP.NET Core server with `dotnet run`, which builds it and publishes its client.
dotnet build samples/Ssr/Ssr.AspNetCore -nologo -v q -clp:NoSummary

# WasiSsrServerFixture's publish.
dotnet publish samples/Ssr/Ssr.Wasi -o samples/Ssr/Ssr.Wasi/bin/e2e -nologo -v q -clp:NoSummary
