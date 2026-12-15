#!/bin/sh
# Usage: tests/il/run.sh [mod.dll]  (default /tmp/bw/review_core.dll). Needs /home/claude/refs (game + MonoMod DLLs).
set -e
HERE=$(cd "$(dirname "$0")" && pwd); R=${REFS:-/home/claude/refs}; OUT=${OUT:-/tmp/bw-il-test}; DLL=${1:-/tmp/bw/review_core.dll}
mkdir -p "$OUT"; cp "$R"/*.dll "$OUT"/ 2>/dev/null || true; cp "$DLL" "$OUT/mod.dll"
mcs -nowarn:1685 -r:"$OUT/Mono.Cecil.dll" -r:"$OUT/MonoMod.Utils.dll" -out:"$OUT/ILPatchCheck.exe" "$HERE/ILPatchCheck.cs"
cd "$OUT" && MONO_PATH="$OUT" mono ILPatchCheck.exe "$R/Assembly-CSharp.dll" "$OUT/mod.dll"
