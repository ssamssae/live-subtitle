#!/bin/bash
# 실시간 자막 앱 꾸러미 만들기: swift build → 실시간 자막.app → 서명 → (선택) /Applications 에 설치.
# 사용: scripts/build-app.sh [--install]
# 서명: 개발 인증서(Apple Development)가 있으면 그것으로 — 다시 빌드해도 권한(시스템 오디오 녹음)이 유지된다.
#       없으면 임시 서명(ad-hoc) — 다시 빌드할 때마다 권한 창이 다시 뜬다.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="$ROOT/build/실시간 자막.app"
cd "$ROOT"
swift build -c release
BIN="$(swift build -c release --show-bin-path)/LiveSubtitle"

mkdir -p "$ROOT/build"
if [[ -d "$APP" ]]; then mv "$APP" "$ROOT/build/.old-$(date +%s).app"; fi
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/LiveSubtitle"
cp "$ROOT/Resources/Info.plist" "$APP/Contents/Info.plist"

ICONSET="$ROOT/build/AppIcon.iconset"
if [[ ! -f "$ROOT/build/AppIcon.icns" ]]; then
  swift "$ROOT/scripts/make-icon.swift" "$ICONSET"
  iconutil -c icns "$ICONSET" -o "$ROOT/build/AppIcon.icns"
fi
cp "$ROOT/build/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns"

if codesign --force --sign "Apple Development" --timestamp=none "$APP" 2>/dev/null; then
  echo "서명: Apple Development"
else
  codesign --force --sign - "$APP"
  echo "서명: 임시(ad-hoc)"
fi
codesign --verify --deep "$APP" && echo "서명 확인 ok"

if [[ "${1:-}" == "--install" ]]; then
  DEST="/Applications/실시간 자막.app"
  if [[ -d "$DEST" ]]; then mv "$DEST" "$ROOT/build/.installed-old-$(date +%s).app"; fi
  cp -R "$APP" "$DEST"
  echo "설치: $DEST"
fi
echo "앱: $APP"
