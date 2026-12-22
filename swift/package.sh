#!/bin/bash
# Builds Corner.app (native Swift, one universal binary for Apple Silicon and Intel), signs it ad hoc, zips it to
# out/Corner-Mac-Swift.zip, then renders the panel in a set of states to out/demo-<mode>.png (test renders, each in
# a throwaway data folder). Run on a Mac with Xcode 15 or later:  bash package.sh   (DEMOS=0 skips the renders)
set -euo pipefail
cd "$(dirname "$0")"

swift build -c release --arch arm64 --arch x86_64 --product Corner
BIN="$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)"

rm -rf out
APP=out/Corner.app
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN/Corner" "$APP/Contents/MacOS/Corner"
cp Sources/CornerApp/Resources/*.ttf Sources/CornerApp/Resources/ping.wav Sources/CornerApp/Resources/logo.png Sources/CornerApp/Resources/hotcorner.png "$APP/Contents/Resources/"

# the icon: drawn by the app itself, then cut into an .icns
ICON=out/icon
mkdir -p "$ICON.iconset"
"$APP/Contents/MacOS/Corner" --icon "$ICON.png"
for s in 16 32 128 256 512; do
  sips -z $s $s "$ICON.png" --out "$ICON.iconset/icon_${s}x${s}.png" >/dev/null
  sips -z $((s * 2)) $((s * 2)) "$ICON.png" --out "$ICON.iconset/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICON.iconset" -o "$APP/Contents/Resources/Corner.icns"
rm -rf "$ICON.iconset"
mv "$ICON.png" out/demo-appicon.png # kept with the test renders, to look at

VERSION="${CORNER_VERSION:-1.0}"
cat > "$APP/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Corner</string>
  <key>CFBundleDisplayName</key><string>Corner</string>
  <key>CFBundleIdentifier</key><string>app.corner.todo.swift</string>
  <key>CFBundleExecutable</key><string>Corner</string>
  <key>CFBundleIconFile</key><string>Corner</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>Corner</string>
</dict>
</plist>
EOF

codesign --force --deep --sign - "$APP"
ditto -c -k --keepParent "$APP" out/Corner-Mac-Swift.zip
lipo -info "$APP/Contents/MacOS/Corner"
ls -la out

[ "${DEMOS:-1}" = "0" ] && exit 0

# test renders: each mode starts from an empty data folder. In DEMO_MODES, "settings@2" is a mode in another skin
# (CORNER_SKIN: 0 Sage, 1 Glass, 2 Metal, 3 Ceramic, 4 Paper), written to demo-settings-skin2.png; "settings@0:2"
# starts in the first skin and changes to the second while it is on screen (CORNER_SKIN_TO), written to
# demo-settings-skin0to2.png
# Glass (skin 1) is rendered over a drawn wallpaper: "all@1/dark" names it (CORNER_BACKDROP: light, dark or busy;
# light when none is named), written to demo-all-skin1-dark.png. The glass is light or dark by what the wallpaper is
# like behind the panel; a third part settles it by hand ("all@1/busy/dark", CORNER_GLASS: light or dark), written
# to demo-all-skin1-busy-glassdark.png.
# Those from "launch" to "fullswitch@4" show an animation as frames side by side.
MODES="${DEMO_MODES:-needcard fullneedcard rest resttimeup tasks all adding addtype addlast editing addtype@1 addtype@2 editing@3 addtype@4 fulladdrow fulladdtype fullediting fullediting@1/dark fullneed fullneed@2 fullblocks fullblocks@1 fullblockplan blocks fullblockset checkin@2 habits energy timer timeup nextup fulltimeup fullnextup checkin feedback priority paused glass metal ceramic paper full fullenergy fullplan fullapplied fullstats fullswap fulllong fullreal donetimes fulldonetimes fullhist fullhist@2 fullgrips fullsecmove fullsecmix fullsecall fullsecdrag fullsecdrop fullnapform fullgrips@2 fullsecdrag@1 fulllong@1 fulllong@2 debt nap fullroutines fullroutines@2 settings fullsettings planning order fullmetal fullceramic fullpaper onboard0 onboard1 onboard2 onboard3 rise all@2 energy@3 timeup@4 fullplan@3 fullapplied@2 fullstats@4 launch launchclose hoveropen hoverclose fullswitch fullexit cycleopen cycleclose hoverback hoveragain fullearly hoverbottom hoveropen@2 hoverclose@3 fullswitch@4 all@1 energy@1 settings@1 timeup@1 rise@1 fullenergy@1 fullsettings@1 onboard0@1 all@1/dark energy@1/dark settings@1/dark timeup@1/dark rise@1/dark fullglass/dark fullenergy@1/dark onboard0@1/dark all@1/busy all@1/busy/dark fullenergy@1/busy fullenergy@1/busy/dark rise@1/busy settings@0:1 settings@0:1/dark hoveropen@1 fullswitch@1}"
fail=0
for whole in $MODES; do
  entry="${whole%%/*}"
  back=""
  glass=""
  if [ "$whole" != "$entry" ]; then back="${whole#*/}"; fi
  case "$back" in */*) glass="${back#*/}"; back="${back%%/*}";; esac
  mode="${entry%@*}"
  skin=""
  to=""
  if [ "$entry" != "$mode" ]; then skin="${entry#*@}"; fi
  case "$skin" in *:*) to="${skin#*:}"; skin="${skin%:*}";; esac
  data="$(mktemp -d)"
  png="$PWD/out/demo-$mode${skin:+-skin$skin}${to:+to$to}${back:+-$back}${glass:+-glass$glass}.png"
  CORNER_DATA="$data" CORNER_SKIN="$skin" CORNER_SKIN_TO="$to" CORNER_BACKDROP="$back" CORNER_GLASS="$glass" "$APP/Contents/MacOS/Corner" --demo "$png" "$mode" & pid=$!
  for i in $(seq 1 45); do kill -0 $pid 2>/dev/null || break; sleep 1; done
  kill $pid 2>/dev/null || true
  wait $pid 2>/dev/null || true
  if [ -s "$png" ]; then echo "rendered $whole"; else echo "no render: $whole"; fail=1; fi
  [ -f "$data/error.log" ] && { echo "--- error.log ($whole)"; cat "$data/error.log"; }
  rm -rf "$data"
done
exit $fail
