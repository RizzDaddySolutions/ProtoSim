#!/usr/bin/env bash
# Builds "ProtoSim Remote.app" for macOS. Run on a Mac with the .NET 10 SDK:
#   ./deploy/macos/package-remote.sh            (Apple silicon; pass osx-x64 for Intel Macs)
# The app lands in publish/ProtoSim Remote.app; drag it to /Applications.
set -euo pipefail

RID="${1:-osx-arm64}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/publish/remote-$RID"
APP="$ROOT/publish/ProtoSim Remote.app"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props")"

rm -rf "$OUT" "$APP"
dotnet publish "$ROOT/src/ProtoSim.Remote" -c Release -r "$RID" --self-contained -o "$OUT"

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$OUT/." "$APP/Contents/MacOS/"

# App icon from the repository's SVG (needs only tools that ship with macOS).
if command -v sips &>/dev/null && command -v iconutil &>/dev/null; then
  ICONSET="$(mktemp -d)/ProtoSim.iconset"
  mkdir -p "$ICONSET"
  if qlmanage -t -s 1024 -o "$(dirname "$ICONSET")" "$ROOT/icon.svg" &>/dev/null; then
    SRC="$(dirname "$ICONSET")/icon.svg.png"
    for s in 16 32 128 256 512; do
      sips -z $s $s "$SRC" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
      sips -z $((s*2)) $((s*2)) "$SRC" --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
    done
    iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/ProtoSim.icns" || true
  fi
fi

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>ProtoSim Remote</string>
  <key>CFBundleDisplayName</key><string>ProtoSim Remote</string>
  <key>CFBundleIdentifier</key><string>com.protosim.remote</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>ProtoSimRemote</string>
  <key>CFBundleIconFile</key><string>ProtoSim</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
PLIST

# Ad-hoc signature so the bundle (with its new Info.plist) runs on Apple silicon. A locally built app has no
# quarantine flag, so Gatekeeper lets it open. Use your Developer ID instead to share the app with others.
codesign --force --deep --sign - "$APP"
echo "Built $APP"
