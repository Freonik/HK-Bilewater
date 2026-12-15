#!/bin/sh
# Linux build of Bilewater.dll with mono mcs (C# 7 subset) against the HK 1.5.78 / Modding API v77 DLLs.
# Env:
#   REFS      folder with Assembly-CSharp.dll, MMHOOK_*.dll, PlayMaker.dll, UnityEngine*.dll, Newtonsoft.Json.dll,
#             MonoMod.*.dll, Mono.Cecil.dll  (default: /home/claude/refs; on a real install: <HK>/hollow_knight_Data/Managed)
#   MONO_API  mono reference assemblies (default: /usr/lib/mono/4.7.2-api)
#   OUT       output dll (default: <this folder>/bin/Bilewater.dll)
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
R=${REFS:-/home/claude/refs}
F=${MONO_API:-/usr/lib/mono/4.7.2-api}
OUT=${OUT:-$HERE/bin/Bilewater.dll}
mkdir -p "$(dirname "$OUT")"
for f in Assembly-CSharp.dll MMHOOK_Assembly-CSharp.dll PlayMaker.dll UnityEngine.CoreModule.dll Newtonsoft.Json.dll MonoMod.RuntimeDetour.dll; do
  [ -f "$R/$f" ] || { echo "missing $R/$f (set REFS)"; exit 1; }
done
SRCS=$(find "$HERE/src" -name '*.cs' | sort)
mcs -target:library -langversion:experimental -nostdlib -noconfig -debug -out:"$OUT" \
 -r:$F/mscorlib.dll -r:$F/System.dll -r:$F/System.Core.dll -r:$F/System.Xml.dll -r:$F/Facades/netstandard.dll \
 -r:$R/Assembly-CSharp.dll -r:$R/Assembly-CSharp-firstpass.dll -r:$R/MMHOOK_Assembly-CSharp.dll -r:$R/MMHOOK_PlayMaker.dll -r:$R/PlayMaker.dll \
 -r:$R/UnityEngine.dll -r:$R/UnityEngine.CoreModule.dll -r:$R/UnityEngine.Physics2DModule.dll -r:$R/UnityEngine.ImageConversionModule.dll \
 -r:$R/UnityEngine.AudioModule.dll -r:$R/UnityEngine.AnimationModule.dll -r:$R/UnityEngine.ParticleSystemModule.dll -r:$R/UnityEngine.IMGUIModule.dll \
 -r:$R/UnityEngine.TextRenderingModule.dll -r:$R/UnityEngine.UIModule.dll -r:$R/UnityEngine.UI.dll -r:$R/UnityEngine.InputLegacyModule.dll \
 -r:$R/UnityEngine.AssetBundleModule.dll -r:$R/UnityEngine.JSONSerializeModule.dll -r:$R/UnityEngine.UnityWebRequestModule.dll -r:$R/UnityEngine.UnityWebRequestAudioModule.dll \
 -r:$R/Newtonsoft.Json.dll -r:$R/MonoMod.RuntimeDetour.dll -r:$R/MonoMod.Utils.dll -r:$R/Mono.Cecil.dll \
 $SRCS
echo "Built $OUT"
echo "Install: copy it to <HK>/hollow_knight_Data/Managed/Mods/Bilewater/Bilewater.dll (pack goes to .../Mods/Bilewater/pack/)"
