#!/bin/bash
# 자체 점검: 맥 say 로 영어 문장을 만들어 앱에 실제 속도로 흘려 넣고(--test-file), 한국어 확정 자막이 나오는지 본다.
# 권한·네트워크 없이 돈다. 만든 소리·로그는 임시 폴더에만 두고 끝나면 지운다.
# 사용: scripts/selftest.sh [앱 경로]   (기본 build/실시간 자막.app)
set -uo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="${1:-$ROOT/build/실시간 자막.app}"
BIN="$APP/Contents/MacOS/LiveSubtitle"
[[ -x "$BIN" ]] || { echo "FAIL 앱 없음: $BIN"; exit 2; }
TMP="$(mktemp -d)"
cleanup() { [[ -n "${PID:-}" ]] && kill "$PID" 2>/dev/null; rm -f "$TMP/talk.aiff" "$TMP/run.log"; rmdir "$TMP" 2>/dev/null; }
trap cleanup EXIT
say -v Samantha -o "$TMP/talk.aiff" "Thank you all for coming. Today I want to talk about why we build rockets. The key breakthrough is full and rapid reusability. Nobody could afford to fly." || { echo "FAIL say"; exit 2; }
"$BIN" --debug --test-file "$TMP/talk.aiff" > "$TMP/run.log" 2>&1 &
PID=$!
for _ in $(seq 1 25); do
  sleep 1
  [[ "$(grep -c ' final ' "$TMP/run.log")" -ge 3 ]] && break
done
finals="$(grep -c ' final ' "$TMP/run.log")"
korean="$(grep ' final ' "$TMP/run.log" | grep -c 'ko=.*[가-힣]')"
pair="$(grep -c 'translation pair .* ok' "$TMP/run.log")"
live="$(grep ' live ' "$TMP/run.log" | grep -c 'ko=.*[가-힣]')"
echo "확정 자막 $finals 줄 · 확정 한국어 $korean 줄 · 임시 한국어 $live 번 · 번역 준비 $pair"
grep ' final ' "$TMP/run.log" | sed -E 's/.*final (delay=[0-9.]+s )?en=/  /; s/ \| ko=/ → /'
# 마지막 문장은 소리 입력이 끝나도 확정되지 않을 수 있다(다음 말이 와야 확정) — 확정 2줄 + 임시 2번이면 통과.
if [[ "$pair" -ge 1 && "$korean" -ge 2 && "$live" -ge 2 ]]; then
  echo "PASS selftest"
  exit 0
fi
echo "FAIL selftest"; tail -5 "$TMP/run.log"
exit 1
