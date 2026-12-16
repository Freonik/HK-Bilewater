#!/bin/sh
# Fuzz / property tests of the Unity-free Bilewater logic (see docs/FUZZ.md).
#
#   tests/fuzz/run.sh                         2000 iterations, seeds 1000..2999, minimise, save tests/fuzz/cases/
#   tests/fuzz/run.sh --iterations 200 --seed 5000 --no-minimize
#   tests/fuzz/run.sh --replay tests/fuzz/cases/<dir> <seed>   re-run one saved case (validator + runner output)
#
# Env: REFS (folder with Newtonsoft.Json.dll, default /home/claude/refs), MONO_API (default /usr/lib/mono/4.7.2-api),
#      OUT (build/work folder, default /tmp/bw-fuzz).
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
REPO=$(cd "$HERE/../.." && pwd)
SRC="$REPO/mod/src"
REFS=${REFS:-/home/claude/refs}
F=${MONO_API:-/usr/lib/mono/4.7.2-api}
OUT=${OUT:-/tmp/bw-fuzz}
mkdir -p "$OUT"
cp "$REFS/Newtonsoft.Json.dll" "$OUT/"
mcs -debug -target:exe -nostdlib -noconfig -nowarn:219,168 -out:"$OUT/FuzzRunner.exe" \
  -r:$F/mscorlib.dll -r:$F/System.dll -r:$F/System.Core.dll -r:$F/Facades/netstandard.dll -r:"$OUT/Newtonsoft.Json.dll" \
  "$SRC/Pack/PackModel.cs" "$SRC/Pack/PackPaths.cs" "$SRC/Core/PackLoader.cs" "$SRC/Core/Settings.cs" "$SRC/Core/SaveData.cs" \
  "$SRC/World/WorldLogic.cs" "$SRC/World/WavParser.cs" "$SRC/World/MapLayout.cs" "$SRC/World/MapArt.cs" \
  "$HERE/FuzzRunner.cs"

if [ "$1" = "--replay" ]; then
  CASE=$(cd "$2" && pwd)
  if [ -f "$CASE/pack.tar" ]; then   # names Windows cannot check out: extract to a scratch copy
    rm -rf "$OUT/replay" && mkdir -p "$OUT/replay" && cp "$CASE"/*.json "$OUT/replay/" 2>/dev/null || true
    tar -xf "$CASE/pack.tar" -C "$OUT/replay" && CASE="$OUT/replay"
  fi
  echo "== validate_pack.py --strict"
  python3 -I "$REPO/extractor/validate_pack.py" "$CASE/pack" --strict || true
  echo "== FuzzRunner"
  exec mono --debug "$OUT/FuzzRunner.exe" "$CASE" "${3:-1}"
fi

exec python3 -I "$HERE/fuzz.py" --runner "$OUT/FuzzRunner.exe" --work "$OUT/work" --summary "$OUT/summary.json" "$@"
