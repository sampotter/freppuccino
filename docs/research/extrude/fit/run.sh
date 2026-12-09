#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-dotnet}"
"$DOTNET" run -c Release -- ../bvh/native/profiles.json | tee results.txt
