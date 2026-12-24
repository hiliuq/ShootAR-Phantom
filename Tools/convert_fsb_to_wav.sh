#!/usr/bin/env bash
# Converts every staged FSB5 audio file under Tools/extracted_audio_fsb/
# into Unity-ready .wav clips under Assets/Resources/Audio/.
# Mirrors the source directory layout, so:
#   Tools/extracted_audio_fsb/Weapons/x.fsb -> Assets/Resources/Audio/Weapons/x.wav
#   Tools/extracted_audio_fsb/Aux/x.fsb     -> Assets/Resources/Audio/Aux/x.wav
#   Tools/extracted_audio_fsb/x.fsb         -> Assets/Resources/Audio/x.wav
# Run on Linux / GitHub Codespaces (requires vgmstream-cli).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/Tools/extracted_audio_fsb"
DST="$ROOT/Assets/Resources/Audio"

if [ ! -d "$SRC" ]; then
  echo "No staged FSB directory at $SRC; nothing to convert."
  exit 0
fi

if ! command -v vgmstream-cli >/dev/null 2>&1; then
  echo "vgmstream-cli not found. Install vgmstream-cli first (e.g. from https://github.com/vgmstream/vgmstream/releases)." >&2
  exit 1
fi

mkdir -p "$DST"
count=0
failed=0

while IFS= read -r -d '' f; do
  rel="${f#"$SRC"/}"
  out="$DST/${rel%.fsb}.wav"
  mkdir -p "$(dirname "$out")"
  if vgmstream-cli -o "$out" "$f" >/dev/null 2>&1; then
    echo "Converted: ${rel%.fsb}.wav"
    count=$((count + 1))
  else
    echo "ERROR: failed to convert $rel" >&2
    failed=$((failed + 1))
  fi
done < <(find "$SRC" -type f -name '*.fsb' -print0 | sort -z)

echo "Done. Converted $count FSB5 file(s) into $DST."
if [ "$failed" -gt 0 ]; then
  echo "ERROR: $failed FSB5 file(s) failed to convert." >&2
  exit 1
fi
