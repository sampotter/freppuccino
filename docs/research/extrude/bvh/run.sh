#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-dotnet}"
node export.mjs > fixtures_counts.txt
(cd equality && "$DOTNET" run -c Release -- ../fixtures.json) | tee equality_results.txt
(cd epsilon && "$DOTNET" run -c Release -- ../fixtures.json) | tee epsilon_results.txt
(cd shader && "$DOTNET" run -c Release) | tee shader_results.txt
