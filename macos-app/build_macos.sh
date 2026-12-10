#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DIST_DIR="$SCRIPT_DIR/dist"
APP_DIR="$DIST_DIR/AntigravitySwitcher.app"
CONTENTS_DIR="$APP_DIR/Contents"
MACOS_DIR="$CONTENTS_DIR/MacOS"
RES_DIR="$CONTENTS_DIR/Resources"

echo "==> Building AntigravitySwitcher Universal macOS App (arm64 + x86_64)..."
rm -rf "$DIST_DIR"
mkdir -p "$MACOS_DIR" "$RES_DIR"

swiftc -O \
  -target arm64-apple-macos12.0 \
  -framework Cocoa -framework WebKit \
  "$SCRIPT_DIR/Sources/main.swift" \
  -o "$DIST_DIR/AntigravitySwitcher-arm64"

swiftc -O \
  -target x86_64-apple-macos12.0 \
  -framework Cocoa -framework WebKit \
  "$SCRIPT_DIR/Sources/main.swift" \
  -o "$DIST_DIR/AntigravitySwitcher-x86_64"

lipo -create \
  "$DIST_DIR/AntigravitySwitcher-arm64" \
  "$DIST_DIR/AntigravitySwitcher-x86_64" \
  -output "$MACOS_DIR/AntigravitySwitcher"
rm -f "$DIST_DIR/AntigravitySwitcher-arm64" "$DIST_DIR/AntigravitySwitcher-x86_64"
chmod +x "$MACOS_DIR/AntigravitySwitcher"

cp "$SCRIPT_DIR/Info.plist" "$CONTENTS_DIR/Info.plist"

if [ -d "$REPO_ROOT/antigravity-context-plugin" ]; then
  mkdir -p "$RES_DIR/antigravity-context-plugin"
  cp -R "$REPO_ROOT/antigravity-context-plugin/"* "$RES_DIR/antigravity-context-plugin/"
fi

# Generate crisp 3-color AppIcon.icns (Carbon #141416 + Platinum #F5F5F4 + Signal Crimson #E51937)
ICONSET_DIR="$DIST_DIR/AppIcon.iconset"
mkdir -p "$ICONSET_DIR"
swift - "$ICONSET_DIR" << 'SWIFT_ICON'
import Cocoa
let outDir = CommandLine.arguments[1]
func renderIcon(size: Int, filename: String) {
    let s = CGFloat(size)
    let img = NSImage(size: NSSize(width: s, height: s))
    img.lockFocus()
    let ctx = NSGraphicsContext.current!.cgContext
    let rect = CGRect(x: 0, y: 0, width: s, height: s)
    let path = CGPath(roundedRect: rect.insetBy(dx: s * 0.04, dy: s * 0.04), cornerWidth: s * 0.22, cornerHeight: s * 0.22, transform: nil)
    ctx.setFillColor(CGColor(red: 0.078, green: 0.078, blue: 0.086, alpha: 1.0))
    ctx.addPath(path)
    ctx.fillPath()
    ctx.setStrokeColor(CGColor(red: 0.188, green: 0.188, blue: 0.212, alpha: 1.0))
    ctx.setLineWidth(max(1.0, s * 0.02))
    ctx.addPath(path)
    ctx.strokePath()

    // Outer monochrome ring
    ctx.setStrokeColor(CGColor(red: 0.96, green: 0.96, blue: 0.957, alpha: 1.0))
    ctx.setLineWidth(max(1.5, s * 0.085))
    ctx.setLineCap(.round)
    ctx.addArc(center: CGPoint(x: s * 0.5, y: s * 0.5), radius: s * 0.28, startAngle: 0.35, endAngle: .pi * 1.65, clockwise: false)
    ctx.strokePath()

    // Signal Crimson bolt/accent (#E51937)
    ctx.setFillColor(CGColor(red: 0.898, green: 0.098, blue: 0.216, alpha: 1.0))
    let bolt = CGMutablePath()
    bolt.move(to: CGPoint(x: s * 0.54, y: s * 0.68))
    bolt.addLine(to: CGPoint(x: s * 0.39, y: s * 0.48))
    bolt.addLine(to: CGPoint(x: s * 0.51, y: s * 0.48))
    bolt.addLine(to: CGPoint(x: s * 0.45, y: s * 0.31))
    bolt.addLine(to: CGPoint(x: s * 0.62, y: s * 0.52))
    bolt.addLine(to: CGPoint(x: s * 0.49, y: s * 0.52))
    bolt.closeSubpath()
    ctx.addPath(bolt)
    ctx.fillPath()

    img.unlockFocus()
    if let tiff = img.tiffRepresentation, let rep = NSBitmapImageRep(data: tiff), let png = rep.representation(using: .png, properties: [:]) {
        try? png.write(to: URL(fileURLWithPath: "\(outDir)/\(filename)"))
    }
}
for (sz, name) in [(16,"icon_16x16.png"),(32,"icon_16x16@2x.png"),(32,"icon_32x32.png"),(64,"icon_32x32@2x.png"),(128,"icon_128x128.png"),(256,"icon_128x128@2x.png"),(256,"icon_256x256.png"),(512,"icon_256x256@2x.png"),(512,"icon_512x512.png"),(1024,"icon_512x512@2x.png")] {
    renderIcon(size: sz, filename: name)
}
SWIFT_ICON

iconutil -c icns "$ICONSET_DIR" -o "$RES_DIR/AppIcon.icns"
rm -rf "$ICONSET_DIR"

codesign --force --deep --sign - "$APP_DIR"
touch "$APP_DIR"

echo "==> Running universal binary self-test..."
"$MACOS_DIR/AntigravitySwitcher" --self-test

echo "==> Packaging .zip and .dmg..."
ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" "$DIST_DIR/AntigravitySwitcher-macOS-universal.zip"

DMG_STAGING="$DIST_DIR/dmg-staging"
mkdir -p "$DMG_STAGING"
cp -R "$APP_DIR" "$DMG_STAGING/"
ln -s /Applications "$DMG_STAGING/Applications"
hdiutil create -volname "Antigravity Switcher" -srcfolder "$DMG_STAGING" -ov -format UDZO "$DIST_DIR/AntigravitySwitcher-macOS-universal.dmg"
rm -rf "$DMG_STAGING"

echo "==> Done! Artifacts in $DIST_DIR"
ls -lh "$DIST_DIR"
