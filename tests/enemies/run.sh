#!/bin/sh
# Builds and runs the Unity-free enemy geometry tests (EnemyMath: water-surface sampling, Stilkin ambush strips,
# detector boxes, Miremite surface crawling on fake terrain) with mono mcs.
# Env: MONO_API (default /usr/lib/mono/4.7.2-api)
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
SRC="$HERE/../../mod/src"
F=${MONO_API:-/usr/lib/mono/4.7.2-api}
OUT=${OUT:-/tmp/bw-enemy-tests}
mkdir -p "$OUT"
mcs -target:exe -langversion:7 -nostdlib -noconfig -warnaserror -out:"$OUT/EnemyMathTests.exe" \
  -r:$F/mscorlib.dll -r:$F/System.dll -r:$F/System.Core.dll \
  "$SRC/Enemies/EnemyMath.cs" "$HERE/EnemyMathTests.cs"
mono "$OUT/EnemyMathTests.exe"
