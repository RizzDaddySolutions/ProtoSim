#!/usr/bin/env bash
# Builds ProtoSim.app for macOS. Run on a Mac with the .NET 10 SDK:
#   ./deploy/macos/package-app.sh            (Apple silicon; pass osx-x64 for Intel Macs)
# The app lands in publish/ProtoSim.app; drag it to /Applications. Use File > Connect to server… to work with a
# headless ProtoSim server.
set -euo pipefail

RID="${1:-osx-arm64}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/publish/app-$RID"
APP="$ROOT/publish/ProtoSim.app"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props")"

rm -rf "$OUT" "$APP"
dotnet publish "$ROOT/src/ProtoSim.App" -c Release -r "$RID" --self-contained -o "$OUT"

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$OUT/." "$APP/Contents/MacOS/"
# Transparent icon on Apple's icon grid, so there is no white square around it in the Dock or Finder.
cp "$ROOT/deploy/macos/ProtoSim.icns" "$APP/Contents/Resources/ProtoSim.icns"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>ProtoSim</string>
  <key>CFBundleDisplayName</key><string>ProtoSim</string>
  <key>CFBundleIdentifier</key><string>com.protosim.app</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>ProtoSim</string>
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
