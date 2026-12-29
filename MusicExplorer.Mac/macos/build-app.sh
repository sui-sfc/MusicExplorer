#!/bin/bash
# Apple シリコン用の MusicExplorer.app を作って zip にする。Mac でも Linux（CI）でも動く
# 使い方: MusicExplorer.Mac/macos/build-app.sh [出力先]   省略時は artifacts/ に作る
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
project="$here/../MusicExplorer.Mac.csproj"
out="${1:-$here/../../artifacts}"
mkdir -p "$out"
out="$(cd "$out" && pwd)"

app="$out/MusicExplorer.app"
zip="$out/MusicExplorer-macos-arm64.zip"
rm -rf "$app" "$zip"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

dotnet publish "$project" -c Release -r osx-arm64 -o "$app/Contents/MacOS"
rm -f "$app/Contents/MacOS/"*.pdb

version="$(dotnet msbuild "$project" -getProperty:Version)"
sed "s/@VERSION@/$version/g" "$here/Info.plist" > "$app/Contents/Info.plist"
cp "$here/AppIcon.icns" "$here/../../LICENSE" "$here/../../THIRD_PARTY_NOTICES.md" "$app/Contents/Resources/"

# Apple の開発者証明書は使わず、その場の署名（ad-hoc）だけを付ける。Apple シリコンでは署名がないと起動できない
if [ -z "${RCODESIGN:-}" ] && command -v codesign > /dev/null; then
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
else
    # Linux では https://github.com/indygreg/apple-platform-rs の rcodesign を使う（場所は環境変数 RCODESIGN で指定できる）
    "${RCODESIGN:-rcodesign}" sign "$app"
fi

(cd "$out" && zip -qry "$zip" MusicExplorer.app)
echo "$zip"
