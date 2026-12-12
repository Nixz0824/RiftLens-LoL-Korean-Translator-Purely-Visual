<div align="center">
  <img src="assets/readme/hero.svg" width="100%" alt="RiftLens — screen OCR translation and natural speech for Korean League chat">
</div>

<div align="center">
  <a href="README.md">简体中文</a> · <a href="README.en.md">English</a>
  <br><br>
  <img alt="Platform Windows" src="https://img.shields.io/badge/Windows-10%2F11-082942?style=flat-square">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-7b72ff?style=flat-square">
  <img alt="License MIT" src="https://img.shields.io/badge/License-MIT-08b982?style=flat-square">
  <img alt="Version 2.5.0" src="https://img.shields.io/badge/Version-2.5.0-7b72ff?style=flat-square">
  <img alt="Status MVP" src="https://img.shields.io/badge/Status-MVP-f0a24b?style=flat-square">
</div>

> [!IMPORTANT]
> RiftLens is a working personal MVP, not an official Riot Games product. Read the [compatibility disclaimer](#game-compatibility-and-disclaimer) before use; a low-impact design is not a zero-risk promise.

## RiftLens 2.5

[Download RiftLens 2.5 for Windows x64](https://github.com/Nixz0824/RiftLens-LoL-Korean-Translator-Purely-Visual/releases/tag/v2.5.0)

- **Zero-API-key default local mode + Custom API dual mode.** Works out of the box with no API key required: `LocalSmartTranslationService` translates 30+ high-frequency Korean LoL tactical callouts, 173 Data Dragon champions, official game terms, and `custom_glossary.json` locally in sub-millisecond time, automatically discovers a local Ollama server (`127.0.0.1:11434`) for free local LLM translation, and provides a hero-locked zero-key fallback for free-form chat. Advanced users can switch to **Custom API** or save a DeepSeek/OpenAI-compatible key anytime.
- **Anti-robotic natural voice overhaul.** Upgraded built-in neural speech to **96 kbps** (`audio-24khz-96kbitrate-mono-mp3`), removed artificial `+4Hz` pitch warping, preserved `!`/`?` intonation, added `SpokenTextNaturalizer` (deduplicates repeated `"Speaker says,"` prefixes within 10 s, softens framing by urgency, expands `12:13`/`20s`/`HP`/`TP`/`JG`), added a gentle 100 ms two-tone chime before urgent warnings (`AudioCueGenerator`), and introduced **5 Chinese / 3 English voice presets** (defaulting to natural male teammate `zh-CN-YunxiNeural`).
- **Expressive LLM TTS (`instructions`) & one-click local TTS probe.** Custom OpenAI-compatible TTS now defaults to `gpt-4o-mini-tts` and sends priority/question-aware `instructions` (with cached HTTP 400/422 auto-downgrade). Click **Detect local TTS** in settings to auto-connect local `Kokoro-FastAPI` (`8880`) or `CosyVoice` (`9880`).
- **16.6% smaller portable package (`76.2 MB → 63.58 MB`, `38.83 MB` zip).** Stripped redundant Tesseract `x86`/duplicate `x64` DLLs and doc XMLs from publish output; automated verification expanded to **62 C# self-tests** plus bilingual WebUI checks.

> [!NOTE]
> 2.5 builds on the 2.4 (.NET 10 LTS, 2× faster local OCR, window-targeted 24bpp capture, global hotkeys, LRU caches) local-first privacy architecture under the MIT License. Vision mode remains opt-in and off by default.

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
- **Natural multi-voice neural speech.** Ships with 96 kbps neural presets (`zh-CN-YunxiNeural` natural male teammate by default, plus Xiaoyi, Xiaoxiao, Yunyang, Xiaobei, and English Jenny/Guy/Aria), spoken-text naturalization (same-speaker dedup, cooldown/shorthand expansion), soft urgent chimes, and optional OpenAI `gpt-4o-mini-tts` (`instructions`) or localhost `Kokoro-FastAPI` / `CosyVoice` integration.
- **Game-friendly presentation.** The overlay does not activate, is click-through, and is excluded from its own captures. A compact floating control keeps pause/resume, volume, and drag close at hand.
- **Chinese and English UI.** The interface, AI output, tactical signals, history labels, and voice language switch together and are covered by interaction tests.

## Data flow

<div align="center">
  <img src="assets/readme/workflow-en.svg" width="100%" alt="RiftLens data flow: screenshots and OCR stay local; only text crosses the network boundary">
</div>

| Data | Destination | Persisted by RiftLens |
| --- | --- | --- |
| Selected-region screenshots | Local OCR mode keeps crops in memory for change detection and PaddleOCR/ONNX Runtime. After explicit DeepSeek Vision consent, a local large-obstruction preflight runs first; HUD-only frames stay local; accepted player-chat crops are sent as JPEG at native size. Real-evaluation capture can separately write crops to a chosen local folder | No storage by default; network transfer only after Vision consent and local preflight; local files only after explicit recording |
| New OCR text, speaker label, champion matches, and summary preferences | User-configured OpenAI-compatible translation endpoint | No |
| AI-generated spoken summary | Microsoft Edge online speech when neural speech is enabled | No |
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

### Download 2.5

Open the [v2.5.0 release page](https://github.com/Nixz0824/RiftLens-LoL-Korean-Translator-Purely-Visual/releases/tag/v2.5.0), download `RiftLens-2.5.0-win-x64.zip`, extract the complete folder, and run `RiftLens.exe`. Keep the packaged `WebUI` folder beside the executable.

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
> RiftLens is BYOK (Bring Your Own Key). It does not provide, share, or preconfigure a DeepSeek/OpenAI key. DeepSeek is only the default; the compatible endpoint and model are configurable.

## Interface

The 2.3 workspace keeps the 2.2 single-page layout: API connection, voice controls, system information, and translation history stay visible together. Recognition mode and Vision consent live in settings. In-game translation and floating controls remain lightweight native windows.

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
- AI translation and neural speech depend on the user's network and third-party service availability.
- This remains a personal early MVP. The 2.3 package passes the included automated checks, but users should still scan downloads with current antivirus software and expect real-match edge cases.

## Game compatibility and disclaimer

RiftLens processes screen pixels only. It does not read or modify the game process, inject code, capture game network traffic, automate controls, or send messages. These boundaries reduce integration and performance risk, but **they are not Riot Games approval and do not guarantee compatibility, account safety, or zero ban risk**. Rules and anti-cheat behavior can change; users are responsible for checking current Riot Games terms, platform rules, and local law.

RiftLens isn't endorsed by Riot Games and doesn't reflect the views or opinions of Riot Games or anyone officially involved in producing or managing Riot Games properties. Riot Games and all associated properties are trademarks or registered trademarks of Riot Games, Inc.

League of Legends, champion names, Data Dragon data, and related properties belong to Riot Games or their respective owners. This repository contains no game-client assets; champion-name mappings are used only for interoperability and contextual translation.

## License and third parties

Original RiftLens source code is licensed under the [MIT License](LICENSE), Copyright © 2026 Nixz. Third-party software and data retain their own licenses, including PaddleOCR models, Microsoft ONNX Runtime, Tesseract, tessdata_fast, the Tesseract .NET wrapper, Leptonica, NAudio, Microsoft WebView2, and Riot Data Dragon. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

When Microsoft online speech is used, its voices and service remain subject to Microsoft's terms and availability. RiftLens does not own or resell those voices.

## Contributing and security

- Read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.
- Follow [SECURITY.md](SECURITY.md) for sensitive reports. Never paste keys, private chat, or local paths into a public issue.
- See [CHANGELOG.md](CHANGELOG.md) for notable changes.

Independent developer: **Nixz** (GitHub [@Nixz0824](https://github.com/Nixz0824)). Issues and focused pull requests are welcome; please keep the project small and understandable.
