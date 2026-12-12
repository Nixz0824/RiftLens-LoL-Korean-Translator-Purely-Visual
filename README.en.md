<div align="center">
  <img src="assets/readme/hero.svg" width="100%" alt="RiftLens — screen OCR translation and natural speech for Korean League chat">
</div>

<div align="center">
  <a href="README.md">简体中文</a> · <a href="README.en.md">English</a>
  <br><br>
  <img alt="Platform Windows" src="https://img.shields.io/badge/Windows-10%2F11_x64-082942?style=flat-square">
  <img alt=".NET 10 LTS" src="https://img.shields.io/badge/.NET-10.0_LTS-7b72ff?style=flat-square">
  <img alt="Zero-Key Local" src="https://img.shields.io/badge/Default-Zero--Key_Local-08b982?style=flat-square">
  <img alt="Offline OneCore Voice" src="https://img.shields.io/badge/Voice-Offline_OneCore_+_CosyVoice2-0ea5e9?style=flat-square">
  <img alt="License MIT" src="https://img.shields.io/badge/License-MIT-08b982?style=flat-square">
  <img alt="Version 2.6.0" src="https://img.shields.io/badge/Version-2.6.0-7b72ff?style=flat-square">
  <br><br>
  <a href="#riftlens-26">Highlights</a> ·
  <a href="#modes-and-performance">Modes & Benchmarks</a> ·
  <a href="#data-flow">Privacy & Data Flow</a> ·
  <a href="#quick-start">Quick Start</a> ·
  <a href="#architecture">Architecture</a> ·
  <a href="#game-compatibility-and-disclaimer">Disclaimer</a>
</div>

> [!IMPORTANT]
> RiftLens is a working personal MVP, not an official Riot Games product. Read the [compatibility disclaimer](#game-compatibility-and-disclaimer) before use; a low-impact design is not a zero-risk promise.

## RiftLens 2.6

[Download RiftLens 2.6 for Windows x64](https://github.com/Nixz0824/RiftLens-LoL-Korean-Translator-Purely-Visual/releases/tag/v2.6.0)

- **100% offline Windows OneCore voice engine — zero 403, zero VPN, ~50–120 ms.** Replaced the broken unofficial Edge Read Aloud v1 WebSocket default with official Windows 10/11 WinRT `Windows.Media.SpeechSynthesis` (`WindowsOneCoreSpeechClient`) via zero-dependency COM interop (**0 KB extra bloat**). Synthesizes lossless WAV audio in **46–127 ms** offline across `Kangkang` (male default), `Yaoyao`, `Huihui`, and Win11 Natural voices, enhanced with SSML natural pauses, `SpokenTextNaturalizer`, soft urgent chimes, automatic WAV/MP3 decoding, seamless fallback when custom TTS fails, and a one-click **Preview voice** button.
- **Mainland-China-ready zero-key translation & 110+ offline LoL callouts.** Removed `translate.googleapis.com` (blocked in mainland China / HTTP 429 on shared proxies). Expanded the 100% offline Korean LoL phrase engine to **110+ high-frequency callouts** alongside 173 Data Dragon champions and local Ollama auto-discovery, using the documented public **MyMemory** API as optional zero-key fallback.
- **One-click mainland-China-direct API & studio neural TTS presets.** Updated DeepSeek default model IDs to official **`deepseek-flash`** and added one-click presets for **DeepSeek**, **SiliconFlow** (free LLM + `CosyVoice2-0.5B` studio neural TTS sharing one key), **Zhipu BigModel (`glm-4-flash` free)**, **Alibaba DashScope**, and **Local Ollama / Kokoro-FastAPI / CosyVoice**.
- **Slim 63.62 MB portable build (`38.84 MB` zip) & 63 automated checks.** Includes a live offline Windows OneCore WAV synthesis regression check and bilingual WebUI click tests.

> [!NOTE]
> 2.6 builds on the 2.4/2.5 (.NET 10 LTS, 2× faster local OCR, window-targeted 24bpp capture, global hotkeys, LRU caches, dual-mode zero-key architecture) local-first privacy foundation under the MIT License. Vision mode remains opt-in and off by default.

## Modes and performance

| Layer | Built-in Local (Zero-Key Default) | Custom API / Neural TTS (Optional) |
| :--- | :--- | :--- |
| **OCR** | Bundled PP-OCRv5 Mobile ONNX (100% local, **12–22 ms** warm P50) | Opt-in Vision mode (official `deepseek-flash` multimodal default) |
| **Translation** | **110+ Korean LoL callouts + 173 champions + glossary** (<1 ms) → auto-detected localhost Ollama → documented MyMemory fallback | One-click presets: **DeepSeek (`deepseek-flash`)**, **SiliconFlow** (free LLM), **Zhipu (`glm-4-flash` free)**, **Alibaba DashScope**, **Local Ollama** |
| **Speech** | **100% offline Windows OneCore (`Windows.Media.SpeechSynthesis`)** — `Kangkang` / `Yaoyao` / `Huihui` / Win11 Natural (**46–127 ms** WAV, never 403) + SSML pauses + urgent chime | One-click presets for **SiliconFlow `CosyVoice2-0.5B`** or localhost **`Kokoro-FastAPI` / `CosyVoice`**, with seamless fallback to offline OneCore |
| **Footprint** | **63.6 MB** portable folder (**38.8 MB** zip), no server, no telemetry | Same binary; API keys stored exclusively in Windows Credential Manager |
| **Verification** | **63 C# automated checks** (incl. live offline WAV synthesis & OCR challenge-set gate) + bilingual WebUI click tests | Covers endpoint normalization, `instructions` 400 downgrade, and localhost probing |

## What it is

RiftLens is a Windows screen translator for **Korean League of Legends matches, champion-select chat, and livestreams**. Local OCR remains the default. The experimental DeepSeek V4 Vision mode sends only the selected crop to DeepSeek for literal text transcription after explicit user consent; bundled local OCR concurrently supplies line/colour evidence and constrained official-term corroboration before the existing translation, overlay, and speech pipeline. Free-form player text remains Vision-led.

It does not read game memory, inject into the game, simulate keyboard or mouse input, send chat messages, or bundle an API key.

<div align="center">
  <img src="assets/readme/home-en.png" width="92%" alt="RiftLens 2.3 English single-page desktop interface">
</div>

## Where it helps

| Scenario | What RiftLens does |
| --- | --- |
| Korean-server matches | Recognizes player chat, filters most system events, and translates or speaks important content |
| Champion select | Lets the user select the chat area instead of assuming a fixed HUD position |
| Korean livestreams | Works as a flexible Korean on-screen text translator for stream chat or captions |
| OCR/translation experiments | Provides a compact WinForms, WebView2, PaddleOCR/ONNX Runtime, and OpenAI-compatible reference implementation |

## Highlights

- **Screen-only input.** Select the recognition region and, optionally, a separate translation display region. The main window hides while selecting and returns afterwards.
- **Bundled trilingual OCR.** A shared PP-OCRv5 Mobile detector feeds Korean-English and Chinese-English recognizers. Word-level confidence and Unicode-script fusion preserve all three languages in one line; Tesseract remains an on-device fallback.
- **Rolling-chat handling.** Small-region sampling, change detection, stabilization, partial-line rejection, timestamp cleanup, and scroll deduplication work together.
- **Classify before translating.** The player ID + `(champion):` structure is primary and LoL text colours are supporting evidence only. Tactical pings, kill events, neutral objectives, client reminders, and other system notices have independent, off-by-default switches. Player chat always has priority.
- **Evidence-checked speaker turns.** Consecutive lines from one player are grouped, but a summary may be spoken only when its evidence, numbers, negation, and action claims can be checked against the source. Otherwise the literal overlay remains visible and RiftLens stays silent.
- **Safer speech without erasing emotion.** Normal messages retain meaning. Hostile wording is removed while useful tactics and general emotional tone are preserved where possible.
- **Official regional champion identities.** A 173-champion Korean, Simplified Chinese, Traditional Chinese (`zh_TW`), and English dictionary based on Data Dragon 16.14.1 maps regional names and constrained one-character HUD OCR variants to one stable champion ID.
- **Offline-first local voice + optional studio neural TTS.** Ships with zero-dependency Windows OneCore local speech (`Kangkang`, `Yaoyao`, `Huihui`, and Win11 Natural voices — 46–127 ms offline WAV, never 403), spoken-text naturalization (same-speaker dedup, cooldown/shorthand expansion), SSML pauses, soft urgent chimes, and one-click presets for SiliconFlow `CosyVoice2-0.5B` or localhost `Kokoro-FastAPI` / `CosyVoice`.
- **Game-friendly presentation.** The overlay does not activate, is click-through, and is excluded from its own captures. A compact floating control keeps pause/resume, volume, and drag close at hand.
- **Chinese and English UI.** The interface, AI output, tactical signals, history labels, and voice language switch together and are covered by interaction tests.

## Data flow

<div align="center">
  <img src="assets/readme/workflow-en.svg" width="100%" alt="RiftLens data flow: screenshots and OCR stay local; only text crosses the network boundary">
</div>

| Data | Destination | Persisted by RiftLens |
| --- | --- | --- |
| Selected-region screenshots | Local OCR mode keeps crops in memory for change detection and PaddleOCR/ONNX Runtime. After explicit DeepSeek Vision consent, a local large-obstruction preflight runs first; HUD-only frames stay local; accepted player-chat crops are sent as JPEG at native size. Real-evaluation capture can separately write crops to a chosen local folder | No storage by default; network transfer only after Vision consent and local preflight; local files only after explicit recording |
| New OCR text, speaker label, champion matches, and summary preferences | Built-in Local mode resolves 110+ phrases/glossary on-device, probes localhost Ollama (`127.0.0.1:11434`), and uses MyMemory only for unresolved free-form lines; Custom API mode sends text to your configured endpoint | No |
| Spoken narration text | **Synthesized 100% offline via Windows OneCore (`Windows.Media.SpeechSynthesis`) by default** (zero network). Sent externally only when a cloud TTS endpoint is configured | In-memory LRU cache only |
| API key | Windows Credential Manager under `RiftLens/TranslationApi` | Yes, protected for the current Windows user |
| Other settings and coordinates | `%LOCALAPPDATA%\RiftLens\settings.json`, without the key | Yes |
| Translation history | In memory and on screen by default. If the user enables local saving, JSONL is written under the current user's RiftLens local-data directory | No by default; yes only after explicit opt-in |
| Redacted diagnostics / real-evaluation records | Written only after the user explicitly exports diagnostics or starts a local evaluation capture; never uploaded automatically | User-selected local file or folder |

See [PRIVACY.md](PRIVACY.md) for the complete bilingual privacy notes. Text sent to third-party services is governed by their respective policies.

## Quick start

### Requirements

- Windows 10 22H2 or Windows 11, x64.
- Microsoft Edge WebView2 Runtime, normally present on current Windows installations.
- The smaller build requires .NET 10 Desktop Runtime; the self-contained build does not.
- Borderless windowed mode is recommended. Third-party overlays are not guaranteed in exclusive fullscreen.

### Download 2.6

Open the [v2.6.0 release page](https://github.com/Nixz0824/RiftLens-LoL-Korean-Translator-Purely-Visual/releases/tag/v2.6.0), download `RiftLens-2.6.0-win-x64.zip`, extract the complete folder, and run `RiftLens.exe`. Keep the packaged `WebUI` folder beside the executable.

### Run from source

```powershell
git clone https://github.com/Nixz0824/RiftLens-LoL-Korean-Translator-Purely-Visual.git RiftLens
cd RiftLens
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File ./run.ps1
```

`build.ps1` builds the app and test project, then runs the local regression suite. It never asks for or reads your translation API key.

### First run

1. Select only the chat or on-screen text area you want RiftLens to recognize.
2. Wait for the bundled OCR status to become ready.
3. *(Optional)* Switch to **Custom API** only if you want an external LLM (DeepSeek / OpenAI-compatible). Default **Built-in Local (Zero-Key)** mode works immediately and auto-detects local Ollama if running.
4. Select **Start translating**, then return to the game. The first scan establishes a baseline and does not read old messages aloud.
5. Compare the “OCR source” and translation columns in the home-page history card to tune HUD scale, chat font size, and selection bounds.

> [!NOTE]
> **Zero-key local by default; BYOK for Custom API.** RiftLens works out of the box without any API key. When switching to Custom API mode, RiftLens never provides, shares, or pre-configures anyone's key — your key is kept solely in Windows Credential Manager.

## Interface

The 2.6 workspace keeps the clean porcelain single-page layout: translation readiness, voice controls (including one-click **Preview voice**), system info, and live history stay visible together. Translation mode, provider presets, offline OneCore voices, local TTS probing, and Vision consent live in the settings drawer. In-game overlays and floating controls remain lightweight native windows.

## Architecture

```text
RiftLens/
├─ Models/       Settings, regions, and translation contracts
├─ Services/     Capture, preprocessing, OCR, deduplication, classification, AI, and speech
├─ UI/           WinForms shell, region selector, translation overlay, and floating control
├─ WebUI/        Locally packaged HTML, CSS, and JavaScript UI
└─ Assets/       Champion dictionary and Korean/Chinese/English OCR models

RiftLens.SelfTest/
├─ Program.cs                    Core and boundary regression tests
└─ webui-interaction-test.js     Real click tests for Chinese and English UI
```

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for responsibilities, thread boundaries, and extension points. The project intentionally remains two .NET projects with no server, database, or heavy frontend toolchain.

## Build and test

```powershell
# Build and run core self-tests
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1

# Run bilingual WebUI click tests separately (Microsoft Edge required)
node ./RiftLens.SelfTest/webui-interaction-test.js

# Smaller output; .NET 10 Desktop Runtime required on the target PC
powershell -NoProfile -ExecutionPolicy Bypass -File ./publish.ps1

# Larger standalone output
powershell -NoProfile -ExecutionPolicy Bypass -File ./publish.ps1 -SelfContained
```

Outputs go only to the Git-ignored `artifacts/` directory. Windows CI builds, runs core tests, checks both UI languages, and produces a downloadable build artifact without publishing a release.

## Current limitations

- OCR accuracy varies with chat size, HUD scale, moving backgrounds, font outlines, stream compression, and selected bounds; no fixed accuracy rate is claimed yet.
- Classification favors avoiding system-message speech, but new client versions and custom localization may still introduce unknown formats.
- Capture regions follow the League client as window-relative ratios when the client can be identified; absolute-screen fallback regions may still need re-selection after display or resolution changes.
- Optional cloud AI and cloud TTS depend on network and provider availability; default local OCR, local phrase translation, and Windows OneCore speech work completely offline.
- This remains a personal open-source project. The 2.6 release passes all **63 automated C# self-tests** and bilingual WebUI interaction checks, though users should still scan downloads with antivirus software and expect real-match edge cases.

## Game compatibility and disclaimer

RiftLens processes screen pixels only. It does not read or modify the game process, inject code, capture game network traffic, automate controls, or send messages. These boundaries reduce integration and performance risk, but **they are not Riot Games approval and do not guarantee compatibility, account safety, or zero ban risk**. Rules and anti-cheat behavior can change; users are responsible for checking current Riot Games terms, platform rules, and local law.

RiftLens isn't endorsed by Riot Games and doesn't reflect the views or opinions of Riot Games or anyone officially involved in producing or managing Riot Games properties. Riot Games and all associated properties are trademarks or registered trademarks of Riot Games, Inc.

League of Legends, champion names, Data Dragon data, and related properties belong to Riot Games or their respective owners. This repository contains no game-client assets; champion-name mappings are used only for interoperability and contextual translation.

## License and third parties

Original RiftLens source code is licensed under the [MIT License](LICENSE), Copyright © 2026 Nixz. Third-party software and data retain their own licenses, including PaddleOCR models, Microsoft ONNX Runtime, Tesseract, tessdata_fast, the Tesseract .NET wrapper, Leptonica, NAudio, Microsoft WebView2, and Riot Data Dragon. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Built-in offline speech uses the standard Windows `Windows.Media.SpeechSynthesis` API already present on Windows; any optional cloud TTS endpoint you configure remains governed by that provider's terms.

## Contributing and security

- Read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.
- Follow [SECURITY.md](SECURITY.md) for sensitive reports. Never paste keys, private chat, or local paths into a public issue.
- See [CHANGELOG.md](CHANGELOG.md) for notable changes.

Independent developer: **Nixz** (GitHub [@Nixz0824](https://github.com/Nixz0824)). Issues and focused pull requests are welcome; please keep the project small and understandable.
