#!/usr/bin/env bash
set -euo pipefail

SRC_PLUGIN="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DST_PLUGIN="$HOME/.gemini/config/plugins/antigravity-context-monitor"

mkdir -p "$DST_PLUGIN"
cp "$SRC_PLUGIN/plugin.json" "$DST_PLUGIN/plugin.json"
for sub in assets sidecars skills; do
  if [ -d "$SRC_PLUGIN/$sub" ]; then
    rm -rf "$DST_PLUGIN/$sub"
    cp -R "$SRC_PLUGIN/$sub" "$DST_PLUGIN/$sub"
  fi
done

echo "Installed antigravity-context-monitor plugin to $DST_PLUGIN"
