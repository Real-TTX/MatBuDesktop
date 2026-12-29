#!/bin/sh
# Writes matbu-update.json for the packages in a folder: MatBu itself and MatLauncher find new versions by it.
#   scripts/write-manifest.sh <folder> <version> <channel> <build number>
set -eu
cd "$1"
sum() { sha256sum "$1" | cut -d' ' -f1; }
for file in MatBuSetup.exe MatBu-macOS-arm64.zip MatBu-macOS-x64.zip MatBu-macOS-arm64.dmg MatBu-macOS-x64.dmg MatBu-linux-x64.tar.gz; do [ -s "$file" ] || { echo "$file is missing" >&2; exit 1; }; done
cat > matbu-update.json <<JSON
{
  "version": "$2",
  "channel": "$3",
  "buildNumber": $4,
  "setup": "MatBuSetup.exe",
  "sha256": "$(sum MatBuSetup.exe)",
  "publishedAt": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "packages": {
    "win-x64": { "file": "MatBuSetup.exe", "sha256": "$(sum MatBuSetup.exe)" },
    "osx-arm64": { "file": "MatBu-macOS-arm64.zip", "sha256": "$(sum MatBu-macOS-arm64.zip)" },
    "osx-x64": { "file": "MatBu-macOS-x64.zip", "sha256": "$(sum MatBu-macOS-x64.zip)" },
    "linux-x64": { "file": "MatBu-linux-x64.tar.gz", "sha256": "$(sum MatBu-linux-x64.tar.gz)" }
  }
}
JSON
jq -e . matbu-update.json
