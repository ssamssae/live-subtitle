# Third-party notices

The Windows app in `windows/` uses the pieces below. The Mac app does not use them.
Models are not stored in this repository. On first launch the app downloads them from the official addresses and checks the byte size and SHA-256 before use.

## NAudio

- Purpose: WASAPI loopback (PC audio) and microphone capture
- License: MIT
- Source: https://github.com/naudio/NAudio

## Whisper.net

- Purpose: .NET bindings for whisper.cpp
- License: MIT
- Source: https://github.com/sandrohanea/whisper.net

## whisper.cpp and the English speech model

- Purpose: on-device English transcription (`ggml-base.en.bin`)
- License: MIT
- Runtime source: https://github.com/ggerganov/whisper.cpp
- Model source: https://huggingface.co/ggerganov/whisper.cpp
- File: `ggml-base.en.bin`
- Size: 147964211 bytes
- SHA-256: `a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002`
- The weights are the OpenAI Whisper base English model, published for whisper.cpp. Whisper is MIT.

## LLamaSharp

- Purpose: run a GGUF translation model on the CPU
- License: MIT
- Source: https://github.com/SciSharp/LLamaSharp

## llama.cpp

- Purpose: CPU inference runtime used by LLamaSharp
- License: MIT
- Source: https://github.com/ggerganov/llama.cpp

## Qwen3-4B (Q4_K_M GGUF)

- Purpose: on-device English-to-Korean translation
- License: Apache-2.0
- Source: https://huggingface.co/Qwen/Qwen3-4B-GGUF
- File: `Qwen3-4B-Q4_K_M.gguf`
- Size: 2497280256 bytes
- SHA-256: `7485fe6f11af29433bc51cab58009521f205840f5b4ae3a32fa7f92e8534fdf5`
- Copyright: Alibaba Cloud, Qwen team
- Apache-2.0 allows commercial use and has no country exclusion, so use in Korea is allowed.
- Thinking is turned off by starting the assistant turn with an empty think block (`<think>`, a blank line, `</think>`). A block with no blank line does not stop this model. If a line still contains Hanja or Cyrillic, the app translates that line once more and then drops those characters.

## .NET 8 and helper packages

- Purpose: the runtime and WPF that ship inside the self-contained zip, plus CommunityToolkit.HighPerformance, System.Linq.Async and System.Interactive.Async used by LLamaSharp
- License: MIT
- Source: https://github.com/dotnet/runtime , https://github.com/dotnet/wpf , https://github.com/CommunityToolkit/dotnet , https://github.com/dotnet/reactive

The full license texts are in `windows/THIRD-PARTY-LICENSES.txt`, which is also inside the zip.

## This application

- License: MIT
- Copyright (c) 2026 Kang Daejong
- See `LICENSE`
