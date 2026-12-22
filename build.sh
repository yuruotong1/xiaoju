#!/bin/zsh
# Build only. Do not replace an installed app, change permissions or start recording.
set -eu
cd "${0:A:h}"
python tools/icon.py
/usr/bin/iconutil --convert icns build/Orange.iconset -o build/Orange.icns
args=(--noconfirm --windowed --onedir --name 小橘 --icon "$PWD/build/Orange.icns"
      --add-data "$PWD/src/orange.png:." --osx-bundle-identifier local.xiaoju.recorder
      --hidden-import HIServices --hidden-import Quartz.CoreGraphics
      --hidden-import CoreFoundation --hidden-import Foundation --hidden-import AppKit)
if [[ -n "${SIGN_IDENTITY:-}" ]]; then
    args+=(--codesign-identity "$SIGN_IDENTITY")
fi
if /usr/bin/xcode-select -p >/dev/null 2>&1; then
    python -m PyInstaller "${args[@]}" src/record.py
elif [[ "$(uname -m)" == arm64 ]]; then
    python tools/pack_arm64.py "${args[@]}" src/record.py
else
    echo "Xcode Command Line Tools required on this architecture."
    exit 1
fi
/usr/bin/codesign --verify --deep --strict dist/小橘.app
/usr/bin/codesign -dr- dist/小橘.app
