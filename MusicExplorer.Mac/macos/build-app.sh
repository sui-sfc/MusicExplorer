#!/bin/bash
# MusicExplorer.app を作って zip にする（macOS で実行する）
# 使い方: MusicExplorer.Mac/macos/build-app.sh [arm64|x64] [出力先]   省略時はこの Mac の CPU 用を artifacts/ に作る
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
project="$here/../MusicExplorer.Mac.csproj"
arch="${1:-$([ "$(uname -m)" = arm64 ] && echo arm64 || echo x64)}"
out="${2:-$here/../../artifacts}"
mkdir -p "$out"
out="$(cd "$out" && pwd)"

app="$out/$arch/MusicExplorer.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

dotnet publish "$project" -c Release -r "osx-$arch" -o "$app/Contents/MacOS"
rm -f "$app/Contents/MacOS/"*.pdb

version="$(dotnet msbuild "$project" -getProperty:Version)"
sed "s/@VERSION@/$version/g" "$here/Info.plist" > "$app/Contents/Info.plist"
cp "$here/AppIcon.icns" "$here/../../LICENSE" "$here/../../THIRD_PARTY_NOTICES.md" "$app/Contents/Resources/"

# Apple の開発者証明書は使わず、その場の署名（ad-hoc）だけを付ける。Apple シリコンでは署名がないと起動できない
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

ditto -c -k --keepParent "$app" "$out/MusicExplorer-macos-$arch.zip"
echo "$out/MusicExplorer-macos-$arch.zip"
