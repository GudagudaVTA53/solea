#!/usr/bin/env bash
# Build Soléa thành một file .exe duy nhất (chạy trên Linux/WSL).
# Cần: dotnet-sdk-8.0, mono-devel, curl, unzip
#   bash build.sh         -> out/Soléa.exe
#   bash build.sh test    -> test/Soléa.exe (bản chạy kiểm thử)
set -euo pipefail
cd "$(dirname "$0")"
LHM=0.9.6; PM=2.6.1
D=deps; mkdir -p "$D/lhm"
GH=https://github.com
get() { [ -s "$D/$1" ] || curl -fsSL -o "$D/$1" "$2"; }
get lhm.zip "$GH/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v$LHM/LibreHardwareMonitor.zip"
get PresentMon.exe "$GH/GameTechDev/PresentMon/releases/download/v$PM/PresentMon-$PM-x64.exe"
get PawnIO_setup.exe "$GH/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe"
[ -f "$D/lhm/LibreHardwareMonitorLib.dll" ] || unzip -qo "$D/lhm.zip" -d "$D/lhm"

OUT=out; ARGS=(-target:winexe)
if [ "${1:-}" = test ]; then OUT=test; ARGS=(-target:exe -define:TEST); fi
mkdir -p "$OUT"

API=/usr/lib/mono/4.7.2-api
for d in mscorlib System System.Core System.Drawing System.Windows.Forms System.Xml Facades/netstandard Facades/System.Runtime; do ARGS+=("-r:$API/$d.dll"); done
ARGS+=("-r:$D/lhm/LibreHardwareMonitorLib.dll")
for f in "$D"/lhm/*.dll; do
  n=$(basename "$f")
  case $n in Aga*|OxyPlot*|Microsoft.Win32.Task*) ;; *) ARGS+=("-resource:$f,lib/$n");; esac
done
ARGS+=("-resource:$D/PresentMon.exe,lib/PresentMon.exe" "-resource:$D/PawnIO_setup.exe,lib/PawnIO_setup.exe"
       "-resource:src/app.ico,app.ico" "-resource:THIRD-PARTY-LICENSES.txt,licenses.txt")

SDK=$(dotnet --list-sdks | tail -1 | sed -E 's/^([^ ]+) \[(.+)\]$/\2\/\1/')
dotnet "$SDK/Roslyn/bincore/csc.dll" -nologo -noconfig -nostdlib+ -langversion:latest -optimize+ -platform:x64 \
  -win32manifest:src/app.manifest -win32icon:src/app.ico "${ARGS[@]}" "-out:$OUT/Soléa.exe" src/*.cs
echo "Xong: $OUT/Soléa.exe"
