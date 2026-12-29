#!/bin/sh
# Stand-in for ODAFileConverter.exe (Linux test only): "<in folder>" "<out folder>" <version> DWG 0 1 "<filter>".
[ -d "$1" ] && [ -d "$2" ] && [ "$4" = "DWG" ] && [ -f "$1/$7" ] || { echo "bad arguments: $*"; exit 2; }
base=$(basename "$7" .dxf)
printf 'FAKE DWG %s from %s\n' "$3" "$7" > "$2/$base.dwg"
