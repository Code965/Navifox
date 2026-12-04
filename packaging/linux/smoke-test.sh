#!/usr/bin/env bash
set -euo pipefail
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
version="${1:?Indicare la versione}"
output="$root/artifacts/linux-packages"
mkdir -p "$root/bin/linux-smoke"
export NAVIFOX_DATA_DIR="$(mktemp -d)"
export NAVIFOX_LANGUAGE=it
printf '{"CheckUpdatesOnStartup":false,"OfferCrashReports":false,"RestoreSession":false}' > "$NAVIFOX_DATA_DIR/settings.json"
sudo apt-get install -y -- "$output/Navifox-$version-linux-x64.deb"
timeout 45s xvfb-run -a /opt/navifox/Navifox --screenshot "$root/bin/linux-smoke/deb-startup.png"
test -s "$root/bin/linux-smoke/deb-startup.png"
appimage="$(find "$output" -maxdepth 1 -name '*.AppImage' -print -quit)"
test -n "$appimage"
chmod +x "$appimage"
export APPIMAGE_EXTRACT_AND_RUN=1
timeout 45s xvfb-run -a "$appimage" --screenshot "$root/bin/linux-smoke/appimage-startup.png"
test -s "$root/bin/linux-smoke/appimage-startup.png"
