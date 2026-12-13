#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DIST_DIR="$SCRIPT_DIR/dist"
APP_DIR="$DIST_DIR/GravityHub.app"
CONTENTS_DIR="$APP_DIR/Contents"
MACOS_DIR="$CONTENTS_DIR/MacOS"
RES_DIR="$CONTENTS_DIR/Resources"

echo "==> Building GravityHub Universal macOS App (arm64 + x86_64)..."
rm -rf "$DIST_DIR"
mkdir -p "$MACOS_DIR" "$RES_DIR"

swiftc -O \
  -target arm64-apple-macos12.0 \
  -framework Cocoa -framework WebKit \
  "$SCRIPT_DIR/Sources/main.swift" \
  -o "$DIST_DIR/GravityHub-arm64"

swiftc -O \
  -target x86_64-apple-macos12.0 \
  -framework Cocoa -framework WebKit \
  "$SCRIPT_DIR/Sources/main.swift" \
  -o "$DIST_DIR/GravityHub-x86_64"

lipo -create \
  "$DIST_DIR/GravityHub-arm64" \
  "$DIST_DIR/GravityHub-x86_64" \
  -output "$MACOS_DIR/GravityHub"
rm -f "$DIST_DIR/GravityHub-arm64" "$DIST_DIR/GravityHub-x86_64"
chmod +x "$MACOS_DIR/GravityHub"

cp "$SCRIPT_DIR/Info.plist" "$CONTENTS_DIR/Info.plist"

if [ -d "$REPO_ROOT/antigravity-context-plugin" ]; then
  mkdir -p "$RES_DIR/antigravity-context-plugin"
  cp "$REPO_ROOT/antigravity-context-plugin/plugin.json" "$RES_DIR/antigravity-context-plugin/"
  for sub in assets sidecars skills; do
    if [ -d "$REPO_ROOT/antigravity-context-plugin/$sub" ]; then
      cp -R "$REPO_ROOT/antigravity-context-plugin/$sub" "$RES_DIR/antigravity-context-plugin/"
    fi
  done
fi

# App icon: pre-rendered Gravity Hub iconset (transparent Antigravity-colored arch + wide white brush)
iconutil -c icns "$SCRIPT_DIR/Resources/gravity-hub.iconset" -o "$RES_DIR/AppIcon.icns"

codesign --force --deep --sign - "$APP_DIR"
touch "$APP_DIR"

echo "==> Running universal binary self-test..."
"$MACOS_DIR/GravityHub" --self-test

echo "==> Packaging .zip and .dmg..."
ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" "$DIST_DIR/GravityHub-macOS-universal.zip"

DMG_STAGING="$DIST_DIR/dmg-staging"
mkdir -p "$DMG_STAGING"
cp -R "$APP_DIR" "$DMG_STAGING/"
ln -s /Applications "$DMG_STAGING/Applications"
hdiutil create -volname "Gravity Hub" -srcfolder "$DMG_STAGING" -ov -format UDZO "$DIST_DIR/GravityHub-macOS-universal.dmg"
rm -rf "$DMG_STAGING"

echo "==> Done! Artifacts in $DIST_DIR"
ls -lh "$DIST_DIR"
