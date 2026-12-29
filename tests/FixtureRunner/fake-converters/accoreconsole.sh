#!/bin/sh
# Stand-in for AutoCAD's accoreconsole.exe (Linux test only): /i "<drawing>" /s "<script>" /l en-US.
# Reads the SAVEAS line of the script and writes a marker "DWG" there. FAKE_MODE: ok (default), fail, hang.
[ "$1" = "/i" ] && [ "$3" = "/s" ] && [ "$5" = "/l" ] || { echo "bad arguments: $*"; exit 2; }
head -c 20 "$2" | grep -q SECTION || { echo "input is not a DXF: $2"; exit 2; }
line=$(grep -a "SAVEAS" "$4")
out=$(printf '%s' "$line" | sed 's/^[^"]*"\(.*\)"[^"]*$/\1/' | tr -d '\r')
ver=$(printf '%s' "$line" | awk '{print $2}')
printf 'R\0e\0d\0i\0r\0e\0c\0t\0 \0o\0k\0\n'
case "${FAKE_MODE:-ok}" in
  fail) echo "Command: _.SAVEAS - invalid"; exit 1 ;;
  hang) sleep 30; exit 0 ;;
esac
printf 'FAKE DWG %s from %s\n' "$ver" "$(basename "$2")" > "$out"
echo "saved $out"
