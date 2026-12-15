#!/bin/sh
# Builds and runs the Unity-free core tests with mono mcs.
# Env: REFS (folder with Newtonsoft.Json.dll, default /home/claude/refs), MONO_API (default /usr/lib/mono/4.7.2-api)
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
SRC="$HERE/../../mod/src"
REFS=${REFS:-/home/claude/refs}
F=${MONO_API:-/usr/lib/mono/4.7.2-api}
OUT=${OUT:-/tmp/bw-core-tests}
mkdir -p "$OUT"
cp "$REFS/Newtonsoft.Json.dll" "$OUT/"
mcs -target:exe -nostdlib -noconfig -warnaserror -out:"$OUT/CoreTests.exe" \
  -r:$F/mscorlib.dll -r:$F/System.dll -r:$F/System.Core.dll -r:$F/Facades/netstandard.dll -r:"$OUT/Newtonsoft.Json.dll" \
  "$SRC/Pack/PackModel.cs" "$SRC/Core/PackLoader.cs" "$SRC/Core/Settings.cs" "$SRC/Core/SaveData.cs" \
  "$SRC/World/WorldLogic.cs" "$SRC/World/WavParser.cs" "$HERE/CoreTests.cs"
mono "$OUT/CoreTests.exe" "$HERE/sample_pack"
