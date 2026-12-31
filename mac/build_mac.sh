#!/bin/bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
VERSION="${1:-1.5.0}"

APP_NAME="豆包每日自动签到助手"
EXEC_NAME="DoubaoAutoCheckIn"
BUILD_DIR="$SCRIPT_DIR/build"
DIST_DIR="$SCRIPT_DIR/dist"
APP_BUNDLE="$DIST_DIR/${APP_NAME}.app"

rm -rf "$BUILD_DIR" "$DIST_DIR"
mkdir -p "$BUILD_DIR" "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

SOURCES=(
  "$SCRIPT_DIR/Sources/Models.swift"
  "$SCRIPT_DIR/Sources/AppLocator.swift"
  "$SCRIPT_DIR/Sources/Permissions.swift"
  "$SCRIPT_DIR/Sources/MacAutomation.swift"
  "$SCRIPT_DIR/Sources/RecognitionEngine.swift"
  "$SCRIPT_DIR/Sources/CheckInRunner.swift"
  "$SCRIPT_DIR/Sources/AutoUpdater.swift"
  "$SCRIPT_DIR/Sources/AppDelegate.swift"
  "$SCRIPT_DIR/Sources/main.swift"
)

COMMON_FLAGS=(
  -O
  -framework AppKit
  -framework Foundation
  -framework Vision
  -framework CoreGraphics
  -framework CoreImage
  -framework ApplicationServices
  -framework UserNotifications
  -framework Network
  -framework UniformTypeIdentifiers
)

echo ">>> Building arm64 (Apple Silicon: M1/M2/M3/M4)..."
swiftc -target arm64-apple-macos12.0 "${COMMON_FLAGS[@]}" "${SOURCES[@]}" -o "$BUILD_DIR/${EXEC_NAME}_arm64"

echo ">>> Building x86_64 (Intel Mac)..."
swiftc -target x86_64-apple-macos12.0 "${COMMON_FLAGS[@]}" "${SOURCES[@]}" -o "$BUILD_DIR/${EXEC_NAME}_x86_64"

echo ">>> Creating Universal binary via lipo..."
lipo -create "$BUILD_DIR/${EXEC_NAME}_arm64" "$BUILD_DIR/${EXEC_NAME}_x86_64" -output "$APP_BUNDLE/Contents/MacOS/${EXEC_NAME}"
chmod +x "$APP_BUNDLE/Contents/MacOS/${EXEC_NAME}"

cp "$SCRIPT_DIR/Resources/Info.plist" "$APP_BUNDLE/Contents/Info.plist"
cp "$SCRIPT_DIR/使用说明_Mac版.txt" "$DIST_DIR/使用说明_Mac版.txt"

echo ">>> Ad-hoc signing app bundle..."
codesign --force --deep --sign - "$APP_BUNDLE"
codesign --verify --deep --strict "$APP_BUNDLE"

echo ">>> Verifying binary architectures & CLI version..."
lipo -info "$APP_BUNDLE/Contents/MacOS/${EXEC_NAME}"
"$APP_BUNDLE/Contents/MacOS/${EXEC_NAME}" --test-version

ZIP_PATH="$ROOT_DIR/DoubaoAutoCheckIn-v${VERSION}-macos-universal.zip"
rm -f "$ZIP_PATH"
(cd "$DIST_DIR" && ditto -c -k --sequesterRsrc --keepParent "${APP_NAME}.app" "$BUILD_DIR/app_only.zip" || true)
(cd "$DIST_DIR" && zip -r -y "$ZIP_PATH" "${APP_NAME}.app" "使用说明_Mac版.txt")

echo ">>> macOS Universal package built successfully:"
ls -lh "$ZIP_PATH"
