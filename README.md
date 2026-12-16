# 실시간 자막 (live-subtitle)

맥에서 나오는 영어 소리(유튜브·회의·강의)나 마이크 소리를 **이 맥 안에서만** 받아 적고, 한국어로 바꿔 화면 위 반투명 창에 자막으로 띄우는 맥 앱이에요.
받아쓰기는 애플 SpeechTranscriber, 번역은 애플 Translation 을 써요. 둘 다 기기 안에서 돌아요.

**윈도판도 있어요.** [받기](https://github.com/ssamssae/live-subtitle/releases/latest) · 쓰는 법은 아래 [윈도](#윈도)에 있어요.

## 개인정보
- 소리와 자막을 파일로 남기지 않아요(메모리에서만 처리).
- 네트워크를 쓰지 않아요. 클라우드·유료 API 를 부르지 않아요.
- 처음 한 번은 macOS 가 받아쓰기 모델과 번역 언어팩(영어→한국어)을 내려받을 수 있어요. 이건 시스템이 하는 일이에요.

## 필요한 것
- **macOS 27 이상**, Xcode 27(빌드용).
- 권한: 「맥 소리」를 쓰면 처음에 **시스템 오디오 녹음** 권한 창, 「마이크」를 쓰면 **마이크** 권한 창이 떠요.

## 쓰는 법
- 빌드: `scripts/build-app.sh` → `build/실시간 자막.app`. `--install` 을 붙이면 `/Applications` 에 넣어요.
- 화면: 최근 5문장을 영어(작게)·한국어(크게) 두 줄씩 쌓아요. 말하는 중인 문장은 0.8초마다 임시 번역으로 보이고, 문장이 끝나면 확정돼요.
- 아래 줄: ▶/■ 시작·멈춤, 「맥 소리」/「마이크」 고르기, 가-/가+ 글자 크기, 창은 끌어서 옮겨요.

## 시험
```bash
scripts/build-app.sh
scripts/selftest.sh   # macOS say 로 영어 문장을 만들어 앱에 흘려 넣고 한국어 확정 자막이 나오는지 봐요(권한·네트워크 없이)
```
직접 볼 때: `"build/실시간 자막.app/Contents/MacOS/LiveSubtitle" --debug --test-file <영어 소리 파일>` — 파일을 실제 속도로 흘려 지연·번역을 로그로 보여 줘요.

## 알아 둘 것
최소 OS 를 26 으로 두면 SwiftPM 이 실행 파일의 SDK 칸을 26.0 으로 적고, 그러면 번역 서비스가 깔린 언어팩을 「없음(notInstalled)」으로 봐요. 그래서 최소 OS 는 27 이에요.

라이선스: MIT · Kang Daejong

## 윈도

윈도 PC 에서 나오는 영어 소리(유튜브·회의·강의)나 마이크 소리를 **이 PC 안에서만** 받아 적고, 한국어로 바꿔 화면 위 반투명 창에 자막으로 띄워요.
받아쓰기는 whisper.cpp, 번역은 이 PC 안에서 도는 영→한 모델을 써요.

### 개인정보
- 소리와 자막을 파일로 남기지 않아요. 메모리에서만 처리해요.
- 모델을 처음 받을 때 말고는 네트워크를 쓰지 않아요. 클라우드·유료 API 를 부르지 않아요.

### 필요한 것
- **윈도 10 64비트 이상**.
- 관리자 권한으로 설치하지 않아요. [릴리스](https://github.com/ssamssae/live-subtitle/releases/latest)에서 `LiveSubtitle-win-x64.zip` 을 받아 풀고 `LiveSubtitle.exe` 를 실행해요.
- 처음 켤 때 음성 인식 모델(약 148MB)과 번역 모델(약 2.5GB, Qwen3-4B)을 공식 주소에서 받아요. 크기와 진행이 화면에 보여요. 끊기면 ▶ 로 이어서 받아요.

### 빌드
윈도에서 .NET 8 SDK 로 `windows/build.ps1` 를 실행해요. 결과는 `windows/dist/LiveSubtitle-win-x64.zip` 이에요. 모델은 zip 에 들어 있지 않아요.

### 쓰는 법
- 최근 5문장을 영어(작게)·한국어(크게) 두 줄씩 쌓아요. 말하는 중인 문장은 잠시 보였다가, 말이 끝나면 확정돼요.
- 아래 줄: ▶/■ 시작·멈춤, 「PC 소리」/「마이크」, 가-/가+ 글자 크기. 창은 끌어서 옮겨요. 늘 위에 떠요.
- 시스템 언어가 한국어가 아니면 화면 글이 영어예요.

### 알아 둘 것
- 번역은 이 PC 안에서 도는 작은 모델이 해요. 뜻이 틀리거나 숫자·단어가 빠질 때가 있어요. 중요한 내용은 영어 줄을 같이 봐 주세요.
- 켜 두는 동안 메모리를 3GB 쯤 써요. 그래픽카드는 쓰지 않아요.
- 코드 서명이 없어서 처음에 「PC 보호」 창이 뜰 수 있어요. 「추가 정보」 → 「실행」을 눌러 주세요.
- 창을 닫으면 소리 듣기와 모델이 함께 꺼져요.

### 시험
`LiveSubtitle.exe --debug --test-file <영어 wav>` 는 파일을 실제 속도로 흘려 넣고, 영어 원문·한국어 자막·지연을 로그로 보여 줘요. 이 모드에서는 창을 띄우지 않아요.

---

# live-subtitle (English)

A Mac app that transcribes English audio from your Mac (YouTube, meetings, lectures) or the microphone **on this Mac only**, translates it into Korean, and shows it as subtitles in a translucent window on top of the screen.
Transcription uses Apple SpeechTranscriber and translation uses Apple Translation, both on-device.

## Privacy
- Audio and subtitles are never written to files (memory only).
- No network use. No cloud or paid APIs.
- The first time, macOS may download the speech model and the English→Korean translation language pack. That is done by the system.

## Requirements
- **macOS 27 or later**, Xcode 27 to build.
- Permissions: "Mac audio" asks for **System Audio Recording** the first time; "Microphone" asks for **Microphone**.

## Usage
- Build: `scripts/build-app.sh` → `build/실시간 자막.app`; add `--install` to copy it to `/Applications`.
- The window keeps the last 5 sentences as English (small) + Korean (large) pairs. The sentence being spoken shows a provisional translation every 0.8 s and is finalized when the sentence ends.
- Bottom bar: ▶/■ start/stop, Mac audio / microphone, 가-/가+ font size; drag the window to move it.

## Test
```bash
scripts/build-app.sh
scripts/selftest.sh   # makes English speech with macOS `say`, feeds it to the app and checks that Korean subtitles appear (no permissions, no network)
```

## Note
With a minimum OS of 26, SwiftPM records SDK 26.0 in the binary and the Translation service then reports installed language packs as notInstalled. So the minimum OS is 27.

License: MIT · Kang Daejong

## Windows

A Windows app that transcribes English audio from the PC (YouTube, meetings, lectures) or the microphone **on this PC only**, translates it into Korean, and shows it in a translucent window on top of the screen.
Transcription uses whisper.cpp. Translation uses an on-device English-to-Korean model.

### Privacy
- Audio and subtitles are never written to files. They stay in memory.
- After the first model download, the app does not use the network. It does not call a cloud or paid API.

### Requirements
- **64-bit Windows 10 or later**.
- No administrator install. Download `LiveSubtitle-win-x64.zip` from [Releases](https://github.com/ssamssae/live-subtitle/releases/latest), unzip it and run `LiveSubtitle.exe`.
- On first launch the app downloads a speech model (about 148MB) and a translation model (about 2.5GB, Qwen3-4B) from their official addresses. Size and progress are shown. If the download stops, press ▶ to resume it.

### Build
On Windows, with the .NET 8 SDK, run `windows/build.ps1`. The zip is `windows/dist/LiveSubtitle-win-x64.zip`. Models are not inside the zip.

### Usage
- The window keeps the last 5 sentences as English (small) and Korean (large). The sentence being spoken is provisional, then final when the speech ends.
- Bottom bar: ▶/■ start/stop, PC audio / microphone, 가-/가+ or A-/A+ for text size. Drag the window to move it. It stays on top.
- If Windows is not set to Korean, the on-screen text is English.

### Good to know
- A small model on this PC does the translation. It can get the meaning wrong or drop a number or a word. Check the English line when it matters.
- It uses about 3GB of memory while running. It does not use the graphics card.
- The app is not code-signed, so Windows may show a SmartScreen window the first time. Choose More info, then Run anyway.
- Closing the window stops listening and unloads the models.

### Test
`LiveSubtitle.exe --debug --test-file <english.wav>` plays the file at real speed and logs the English line, the Korean line, and the delay. It does not show the window.
