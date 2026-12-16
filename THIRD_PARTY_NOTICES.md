# Third-party notices

The Windows app in `windows/` uses the pieces below. The Mac app does not use them.
Models are not stored in this repository. On first launch the app downloads them from the official addresses and checks SHA-256 before use.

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

## Qwen2.5-0.5B-Instruct (Q4_K_M GGUF)

- Purpose: on-device English-to-Korean translation
- License: Apache-2.0
- Source: https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF
- File: `qwen2.5-0.5b-instruct-q4_k_m.gguf`
- SHA-256: `74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db`
- Copyright: Alibaba Cloud, Qwen team
- Apache-2.0 allows commercial use and has no country exclusion, so use in Korea is allowed.

## This application

- License: MIT
- Copyright (c) 2026 Kang Daejong
- See `LICENSE`
