#!/bin/bash
set -eu
cd "$(dirname "$0")"
managed="$PWD/../mysummercar_Data/Managed"
bep="${BEPINEX:-$PWD/../BepInEx/core/BepInEx.dll}"
sdk="$(dotnet --list-sdks | tail -1)"
csc="${sdk#*[}"
csc="${csc%]}/${sdk%% *}/Roslyn/bincore/csc.dll"
dotnet "$csc" -nologo -target:library -nostdlib -optimize+ -out:LakeSync.dll \
    -r:"$managed/mscorlib.dll" -r:"$managed/System.dll" -r:"$managed/System.Core.dll" \
    -r:"$managed/UnityEngine.dll" -r:"$managed/PlayMaker.dll" -r:"$bep" Link.cs Plugin.cs
