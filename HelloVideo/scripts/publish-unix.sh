#!/usr/bin/env sh
set -eu

runtime="${1:-linux-x64}"
case "$runtime" in
    linux-x64|linux-arm64|osx-x64|osx-arm64) ;;
    *) printf 'Unsupported runtime: %s\n' "$runtime" >&2; exit 1 ;;
esac
script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
project="$script_dir/../HelloVideo.csproj"
output="$script_dir/../publish/$runtime"

dotnet publish "$project" -c Release -r "$runtime" --self-contained true -o "$output"
case "$runtime" in
    osx-*)
        bundle="$script_dir/../publish/HelloVideo-$runtime.app"
        mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
        cp -R "$output/." "$bundle/Contents/MacOS/"
        cp "$script_dir/../Assets/HelloVideo.icns" "$bundle/Contents/Resources/HelloVideo.icns"
        chmod +x "$bundle/Contents/MacOS/HelloVideo"
        cat > "$bundle/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>HelloVideo</string>
  <key>CFBundleDisplayName</key><string>HelloVideo</string>
  <key>CFBundleIdentifier</key><string>com.hellovideo.player</string>
  <key>CFBundleExecutable</key><string>HelloVideo</string>
  <key>CFBundleIconFile</key><string>HelloVideo.icns</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleDocumentTypes</key><array><dict>
    <key>CFBundleTypeName</key><string>Video</string>
    <key>CFBundleTypeRole</key><string>Viewer</string>
    <key>LSHandlerRank</key><string>Alternate</string>
    <key>CFBundleTypeExtensions</key><array><string>mp4</string><string>mkv</string><string>avi</string><string>mov</string><string>wmv</string><string>webm</string><string>flv</string><string>m4v</string><string>mpg</string><string>mpeg</string><string>ts</string><string>m2ts</string><string>mts</string><string>3gp</string><string>3g2</string><string>vob</string><string>ogv</string><string>ogm</string><string>rmvb</string><string>rm</string><string>asf</string><string>divx</string></array>
  </dict></array>
  <key>CFBundleVersion</key><string>1.0.0</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict></plist>
PLIST
        printf 'macOS app bundle: %s\n' "$bundle"
        ;;
esac
printf 'Published to %s\n' "$output"
