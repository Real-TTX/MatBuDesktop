#!/bin/sh
# Packs a published MatBu into MatBu.app, a disk image and a ZIP.
#   scripts/package-macos.sh <publish folder> <osx-arm64|osx-x64> <version> <build number> <output folder>
set -eu
publish="$1"; rid="$2"; version="$3"; build="$4"; out="$5"
root="$(cd "$(dirname "$0")/.." && pwd)"
id="info.schmoldt.matbu.desktop"
number="$(sed -n 's:.*<MatBuMajor>\(.*\)</MatBuMajor>.*:\1:p' "$root/Directory.Build.props").$(sed -n 's:.*<MatBuMinor>\(.*\)</MatBuMinor>.*:\1:p' "$root/Directory.Build.props").$build"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
app="$work/image/MatBu.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$work/MatBu.iconset" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
# The assembly keeps its name, because the server is called MatBu as well; what people see is MatBu.
mv "$app/Contents/MacOS/MatBuDesktop" "$app/Contents/MacOS/MatBu"
chmod +x "$app/Contents/MacOS/MatBu"

for size in 16 32 128 256 512; do
  sips -z $size $size "$root/branding/matbu-mac-1024.png" --out "$work/MatBu.iconset/icon_${size}x${size}.png" > /dev/null
  sips -z $((size * 2)) $((size * 2)) "$root/branding/matbu-mac-1024.png" --out "$work/MatBu.iconset/icon_${size}x${size}@2x.png" > /dev/null
done
iconutil -c icns "$work/MatBu.iconset" -o "$app/Contents/Resources/MatBu.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>$id</string>
  <key>CFBundleName</key><string>MatBu</string>
  <key>CFBundleDisplayName</key><string>MatBu</string>
  <key>CFBundleExecutable</key><string>MatBu</string>
  <key>CFBundleIconFile</key><string>MatBu</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$number</string>
  <key>CFBundleVersion</key><string>$build</string>
  <key>CFBundleGetInfoString</key><string>MatBu $version</string>
  <key>NSHumanReadableCopyright</key><string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>CFBundleDevelopmentRegion</key><string>de</string>
  <key>NSLocalNetworkUsageDescription</key><string>MatBu sichert deine Ordner auf ein MatBu in deinem Netzwerk.</string>
  <key>NSRemovableVolumesUsageDescription</key><string>MatBu sichert deine Ordner auf dieses Laufwerk.</string>
  <key>NSNetworkVolumesUsageDescription</key><string>MatBu sichert deine Ordner auf dieses Netzlaufwerk.</string>
  <key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/></dict>
</dict>
</plist>
PLIST

# Every .NET program has the same UUID, and macOS remembers its question about the local network by it.
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/MatBu" "$id/$rid"
# Without a certificate of Apple: the first start needs a right click and "Open".
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
ln -s /Applications "$work/image/Programme"
for attempt in 1 2 3 4 5; do
  hdiutil create -volname MatBu -srcfolder "$work/image" -ov -format UDZO "$out/MatBu-macOS-${rid#osx-}.dmg" > /dev/null && break
  [ "$attempt" = 5 ] && exit 1
  sleep $((attempt * 5))
done
cp -R "$app" "$out/"
# For the updates in the app and for MatLauncher.
ditto -c -k --keepParent "$app" "$out/MatBu-macOS-${rid#osx-}.zip"
ls -l "$out"
