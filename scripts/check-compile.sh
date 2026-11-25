#!/usr/bin/env bash
# Type-check the WinUI app on Linux/macOS. The C# compile runs normally; later Windows-only packaging
# steps (resource indexing, self-contained manifests) can't run off Windows, so only C# diagnostics count.
set -uo pipefail
cd "$(dirname "$0")/.."
out=$(dotnet build src/Midgar.App/Midgar.App.csproj -c Release -p:Platform=x64 \
      -p:WindowsAppSDKSelfContained=false -v:m -nologo "$@" 2>&1)
diag=$(grep -E "(error|warning) CS[0-9]+" <<<"$out" | sed "s|$PWD/||; s| \[.*||" | sort -u)
if [ -n "$diag" ]; then echo "$diag"; fi
if grep -q "error CS" <<<"$diag"; then echo "C# compile FAILED"; exit 1; fi
if grep -qE "Midgar.App -> |MSB4062|PriGen|MrtCore" <<<"$out"; then echo "C# compile OK"; exit 0; fi
echo "$out" | tail -20; exit 1
