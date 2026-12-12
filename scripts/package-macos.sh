#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 3 ]]; then
    echo "Usage: bash scripts/package-macos.sh <TaskManager executable> <TaskManager.app path> <version>" >&2
    exit 2
fi

executable=$1
bundle=$2
version=$3
if [[ ! -f $executable || ! -x $executable || $bundle != *.app || ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Expected an executable, an .app output path and a numeric release version." >&2
    exit 2
fi

script_dir=$(cd -- "$(dirname -- "$0")" && pwd -P)
mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
mkdir -p "$bundle/Contents/Library/LaunchDaemons"
install -m 644 "$script_dir/com.github.tdav.taskmanager.ane.plist" "$bundle/Contents/Library/LaunchDaemons/"
plutil -lint "$bundle/Contents/Library/LaunchDaemons/com.github.tdav.taskmanager.ane.plist"
install -m 755 "$executable" "$bundle/Contents/MacOS/TaskManager"
install -m 644 "$script_dir/../src/TaskManager/Assets/Icons/TaskManager.icns" "$bundle/Contents/Resources/TaskManager.icns"
cat > "$bundle/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleIdentifier</key><string>com.github.tdav.taskmanager</string>
    <key>CFBundleName</key><string>TaskManager</string>
    <key>CFBundleDisplayName</key><string>TaskManager</string>
    <key>CFBundleExecutable</key><string>TaskManager</string>
    <key>CFBundleIconFile</key><string>TaskManager.icns</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>CFBundleVersion</key><string>$version</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

plutil -lint "$bundle/Contents/Info.plist"
codesign --force --sign - "$bundle"
codesign --verify --strict "$bundle"
