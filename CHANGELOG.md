# Changelog

All notable user-facing changes will be documented here. The project follows a lightweight form of [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and has not yet promised semantic-version compatibility.

## [2.6.0] - 2026-12-12

### Added

- **100% offline Windows OneCore local speech engine (`WindowsOneCoreSpeechClient`)**: Replaced the broken unofficial Edge Read Aloud v1 WebSocket default (which Microsoft rejected with HTTP 403 after the Oct 2026 v2 DRM rotation) with direct, zero-dependency COM/WinRT interop against the official Windows 10/11 `Windows.Media.SpeechSynthesis.SpeechSynthesizer` API. Synthesizes lossless `RIFF/WAVE` audio in **46–127 ms** completely offline with **0 KB extra package bloat**, supporting built-in Chinese OneCore voices (`onecore:kangkang` natural male default, `onecore:yaoyao` lively female, `onecore:huihui` clear female, `onecore:auto` preferring Win11 Natural voices, and `onecore:en`) plus SSML comma pauses (`<break time="115ms"/>`) and urgency-aware rate modulation.
- **One-click mainland-China-direct provider & neural TTS presets in WebUI**:
  - Translation API presets (`#api-provider-preset`): **DeepSeek (`deepseek-flash`)**, **SiliconFlow 硅基流动** (free LLM + shared key for CosyVoice2 TTS), **Zhipu BigModel 智谱** (`glm-4-flash` official free model), **Alibaba DashScope 阿里云百炼** (`qwen-turbo`), and **Local Ollama** (`127.0.0.1:11434`).
  - High-fidelity TTS presets (`#tts-provider-preset`): Built-in offline voice, **SiliconFlow CosyVoice2-0.5B** (mainland-China direct studio neural voice), **Local Kokoro-FastAPI (`8880`)**, and **Local CosyVoice (`9880`)**.
  - Added an interactive **Preview voice (`#test-speech-button`)** button directly in TTS settings to hear a realistic urgent callout immediately.
- **Automatic WAV & MP3 audio decoding (`NaturalSpeechService.PlayAudio`)**: Sniffs `RIFF/WAVE` vs MP3 headers so both local Windows OneCore and any OpenAI-compatible TTS server (MP3 or WAV) play seamlessly through NAudio with output-device selection, real-time volume, and automatic fallback to local OneCore if a custom remote TTS endpoint is temporarily unreachable.

### Changed

- **Mainland-China-ready zero-key translation (`LocalSmartTranslationService`)**:
  - Removed the unofficial `translate.googleapis.com` fallback (blocked in mainland China without VPN and prone to HTTP 429 CAPTCHAs on shared proxies).
  - Expanded the 100% offline Korean LoL tactical phrase & compound rule engine from 32 to **110+ high-frequency ranked/normal callouts** (lanes, summoner spells, ults, dragon/baron/herald/grubs/atakhan, wards/sweeper, dives, peels, roams, resets, surrender, etc.).
  - Switched optional zero-key free-form fallback to the official documented **MyMemory** free public API (`api.mymemory.translated.net`) with hero placeholder locking, LRU caching, and silent offline degradation.
- **Updated DeepSeek default model IDs (`SettingsSchema` v14)**: Migrated stale `deepseek-v4-flash` / `deepseek-v4-flash-vision-exp` defaults to the official **`deepseek-flash`** model (natively supporting both text and vision), migrated `CustomTtsModel` default from `gpt-4o-mini-tts` to `FunAudioLLM/CosyVoice2-0.5B`, and automatically migrated legacy v13 Edge voice presets to matching `onecore:*` presets.

### Development

- Expanded automated self-test suite to **63 checks**, including a live offline `WindowsOneCoreSpeechClient` WAV synthesis verification (`RIFF/WAVE` header + SSML pacing check) and updated WebUI interaction tests for all new provider/TTS presets and voice preview button.

## [2.5.0] - 2026-12-12

### Added

- **Zero-API-key default local translation mode (`BuiltInLocal`) + optional Custom API mode (`CustomApi`)**: RiftLens now works out of the box without configuring any API key (`SettingsSchema` v13). `LocalSmartTranslationService` resolves 30+ high-frequency Korean/English LoL tactical phrases, all 173 official Data Dragon champions, official game terms, and `custom_glossary.json` 100% locally in sub-millisecond time; for unresolved free-form chat it automatically probes a running local Ollama instance (`127.0.0.1:11434`, preferring `qwen3`/`qwen2.5`/`deepseek`/`gemma`/`llama`), and falls back to hero-locked zero-key light translation (gracefully degrading to local glossary output when offline). Advanced users can switch to `CustomApi` or simply save an API key on the home page.
- **Natural spoken-text rewriting (`SpokenTextNaturalizer`)**: Rewrites stiff subtitle text right before TTS synthesis—suppresses repetitive `"Speaker说，"` prefixes when the same teammate speaks again within 10 seconds, softens framing by urgency (`提醒` for urgent alerts vs light comma for casual chat), expands timestamps (`12:13` → `12分13秒`), cooldowns (`20s` → `20秒`), and residual LoL shorthand (`HP`/`MP`/`CD`/`TP`/`ADC`/`JG`/`SUP`/`MID`/`TOP`/`BOT`), and generates urgency/question-aware `StyleInstruction` prompts for expressive LLM TTS endpoints.
- **Soft urgent audio cue (`AudioCueGenerator`)**: Synthesizes a gentle 100 ms two-tone sine chime (`659 Hz → 880 Hz` with Hann envelope, 0 external audio files) before high-priority (`Priority >= 3`) player warnings, with a dedicated toggle in WebUI settings.
- **Multi-voice 96 kbps Edge presets & local TTS auto-probe (`LocalServiceProbe`)**: Added 5 Chinese neural presets (`zh-CN-YunxiNeural` natural male teammate as the new default, `zh-CN-XiaoyiNeural`, `zh-CN-XiaoxiaoNeural`, `zh-CN-YunyangNeural`, `zh-CN-liaoning-XiaobeiNeural`) and 3 English presets (`en-US-JennyNeural`, `en-US-GuyNeural`, `en-US-AriaNeural`), plus a one-click **Detect local TTS** button in WebUI that probes localhost `8880` (`Kokoro-FastAPI`), `9880` (`CosyVoice`), and `5050` without touching external networks.

### Changed

- **Anti-robotic speech pipeline overhaul**:
  - Upgraded `EdgeNeuralSpeechClient` audio output from `audio-24khz-48kbitrate-mono-mp3` to `audio-24khz-96kbitrate-mono-mp3`, removed the artificial `+4Hz` pitch warp (now natural `+0Hz`), and added dynamic urgency/question speech-rate modulation (`+6%` for urgent alerts, `-5%` for questions).
  - Updated `LocalSpeechPlanner` to preserve trailing `!`/`！`/`?`/`？` punctuation instead of stripping intonation cues before TTS.
  - Updated `OpenAiCompatibleSpeechClient` default model to `gpt-4o-mini-tts` and added optional `instructions` style-prompt transmission with cached HTTP 400/422 automatic downgrade for simpler local TTS servers (such as Kokoro-FastAPI).
  - Expanded `NaturalSpeechService` LRU audio cache key to include `(spokenText, ratePercent, language, priority, voicePreset)`.
- **Slimmed publish output (`-12.6 MB` / `-16.6%`)**: Added `TrimRedundantPublishAssets` in `RiftLens.csproj` to strip unused `x86/` binaries, duplicate `x64/leptonica*` & `x64/tesseract*` native DLLs (already embedded in `RiftLens.dll`), `.xml` docs, and `.lib` files from publish artifacts—bringing the portable publish folder down from **76.2 MB** to **63.58 MB** (**38.83 MB** zipped).

### Development

- Expanded automated self-test suite from 56 to **62 checks** covering zero-key offline & hero-locked fallback translation, spoken-text naturalization & same-speaker deduplication, multi-voice preset resolution, OpenAI TTS `instructions` 400-downgrade caching, local Ollama/TTS probing, and all new v2.5 WebUI controls.

## [2.4.0] - 2026-12-12

### Added

- Upgraded all .NET projects and CI workflows from .NET 8 (EOL 2026-11-10) to **.NET 10 LTS** (`net10.0-windows`).
- Added an OpenAI-compatible API Base URL, translation model, and configurable Vision model editor directly in WebUI settings (unlocking custom OpenAI-compatible VLM endpoints without hardcoding `deepseek-v4-flash-vision-exp`), plus a live Windows audio output device selector powered by NAudio.
- Added an OpenAI-compatible TTS client (`OpenAiCompatibleSpeechClient`, `POST /audio/speech`) with WebUI endpoint/model/voice settings, allowing players to connect OpenAI TTS or local self-hosted neural servers (such as `sherpa-onnx` or `Kokoro-FastAPI`).
- Added optional in-game Win32 global hotkeys (`GlobalHotkeyManager`: `Ctrl+Shift+P` pause/resume, `Ctrl+Shift+M` mute/unmute speech) with a toggle in WebUI runtime preferences (`SettingsSchema` v12).
- Added user-extensible local slang dictionary support via `%LOCALAPPDATA%\RiftLens\custom_glossary.json` (`GameTermGlossary.ReloadCustomGlossary`), merged above official Data Dragon terms while preserving longest-match-first safety.
- Added `--benchmark-all` (cold OCR, scrolling OCR, preflight detectors, and recurring translation workload) and `--eval-accuracy` (textured game-HUD challenge-set CER, classification accuracy, and 0% HUD-leak regression gate).
- Unified and refined the light WebUI workspace (`WebUI/`) with consistent surface hierarchy, hairline borders, compact titlebar layout, and accurate MIT License copy.

### Changed

- Upgraded `ScreenCaptureService` to capture directly in `Format24bppRgb` and prefer DWM-composed window-targeted capture (`PrintWindow` with `PW_CLIENTONLY | PW_RENDERFULLCONTENT`) when anchored to a game window, with automatic blank-frame detection and fallback to desktop capture.
- Hardened `EdgeNeuralSpeechClient` with automatic HTTP 403 `Date`-header clock-skew correction, one transient handshake retry, and `ArrayPool` / `ValueWebSocketReceiveResult` receive buffers.
- Extracted guarded hybrid Vision + local OCR execution out of `CaptureCoordinator` into `VisionHybridExecutor`.
- Upgraded `webui-interaction-test.js` to fall back cleanly between Edge and Chrome using isolated temporary profiles.

### Fixed

- Fixed Hangul character splitting in `PaddleOcrEngine.SegmentWords` on larger font heights (`>= 44 px`), where thin horizontal strokes (such as `ㄴ` in `나`) could fall below the old 8%-height column threshold (`Floor(height * 0.06)` now keeps glyphs intact).
- Fixed a WebUI settings bug where enabling Vision mode overwrote the text-translation model input with the Vision model name.
- Fixed "Recognize only when image changes" (`ChangeOnly = false`): `ImageChangeDetector` now honors `ChangeThreshold <= 0` instead of clamping it back to `0.005`.
- Fixed Vision mode double-deduplication: local OCR previews new lines without mutating `MessageDeduplicator` until the authoritative Vision pass (or local fallback) commits.
- Hardened `NaturalSpeechService` so transient audio device or COM/SAPI exceptions are caught per utterance instead of terminating the background speech worker thread; synchronized queue mutation and disposal.
- Fixed custom display region tracking (`OverlayPlacementService`, `TranslationOverlayForm`, `MainForm`) to resolve window-relative coordinates (`Resolve()`) rather than static absolute coordinates.
- Fixed GDI+/WinForms resource leaks (`MainForm` detached legacy controls & undisposed `_historyList` cards, missing `_overlay`/`_historySaveLock`/`ContextMenuStrip` disposal, undisposed `StringFormat` in `TranslationOverlayForm`, undisposed `Process` handles in `SingleInstance`).
- Hardened `WebWorkspace` WebView2 recovery path selection (uses writable `WebView2Cache` beside the app and falls back to `%TEMP%\RiftLens\WebView2Cache` in read-only install directories), and guarded `SettingsStore.LoadAsync` against null JSON properties.
- Replaced the contradictory non-commercial notice in the WebUI with accurate MIT License copy, wired "Check for updates" to open GitHub Releases, and removed internal tooling copy from evaluation dialogs.
- WebView2 startup now retries `0x800700AA` once, then uses a separate writable cache. Failed controllers are replaced and the original browser directory, settings and API key are preserved. The fallback page offers retry and recommends installing Runtime only when it is actually missing.
- Refined the existing workspace with readable compact headers, larger range hit areas, contextual empty-history guidance, clearer speech badges and keyboard focus indicators while retaining its layout and palette.
- API key saving now supports Enter, inline validation and host-reported errors, with pending states and duplicate-action guards for save/start. Missing-key setup focuses the visible WebView input. Saved keys are cleared from both UI buffers.
- History/settings popovers dismiss consistently and restore focus with Escape. Clearing session history and restoring defaults use native accessible confirmation dialogs. English speech labels now match Jenny, and Chinese preview status reflects the Xiaoxiao voice lock.
- WebUI history shows localized expiry, long-text and other silence reasons, refreshes reason-only changes, and retains translation line breaks. Queue decisions are labeled as queued rather than completed playback, and backend rejection/status messages are visible in the history footer.
- Messages keep a capture-based deadline through OCR, aggregation, translation and TTS. Expired messages and late responses are skipped, requests use the remaining budget, and audio is checked again before playback.
- Player turns complete after eight distinct lines or 2.5 seconds even during continuous chat, preserving the beginning of each turn and its evaluation IDs.
- AI translations require a normal completion and exactly one nonempty result per input line ID. Missing, duplicated, unknown, malformed or truncated results are rejected; output token budgets scale with the turn.
- Long spoken sentences keep their complete subtitles and become silent instead of being cut after semantic validation.
- A text-translation HTTP timeout skips only that turn; the consumer continues processing later messages. Vision timeouts fall back to local OCR and allow subsequent frames to recover.
- Pause now cancels in-flight translation and Vision requests and wakes pending reads. Resume no longer drops the first newly queued message because an earlier read was still waiting.
- Closing awaits listening shutdown asynchronously, including UI-bound continuations. Concurrent stop requests share one shutdown operation, and failed workers are reflected in the running state.
- Settings saves use serialized snapshots, a single write gate, and unique temporary files. Corrupt settings are backed up and reported instead of silently discarded.
- Local callouts and AI translations retain their own original lines and evaluation IDs when splitting a mixed player turn.

### Performance

- Cut warm OCR P50 latency by **57–59%** (`29–54 ms → 12–22 ms`) and total CPU time by **22–43%**, and cut cold (uncached) OCR P50 latency by **41–48%** (`122–288 ms → 72–157 ms`) with **48–67%** fewer managed allocations via single-pass frame BGR extraction, 256-entry normalization LUTs, zero-allocation `SegmentWords` histogram & `OcrColorAnalyzer.AnalyzeBgr`, 64-entry line cache, and modest multi-threaded ONNX execution (`2–3` intra-op threads with `session.intra_op.allow_spinning = 0`). See `docs/PERFORMANCE-2026-12-12.md`.
- Rewrote `ImageChangeDetector` (**4.3× faster**, allocations **-99.4%**) and `VisionUploadGuard` (**11.0× faster**, allocations **-99.3%**) to sample source scanlines directly without per-frame GDI+ bitmaps or heap buffers.
- Added bounded O(1) LRU caches (`LruCache<TKey, TValue>`) for recurring short single-line translations (128 entries, re-running `LocalSpeechPlanner` for the active speaker; cuts repeated short-phrase API calls by 60% in benchmark) and synthesized TTS audio (64 entries / 6 MB, playable offline even during transient TTS cooldowns).
- Enabled `SocketsHttpHandler` connection pooling and GZip/Deflate decompression in translation, Vision, and custom TTS HTTP clients, and cached the JPEG encoder codec statically.
- Reused a single warmed-up `BundledOcrService` instance across listening sessions and OCR tests instead of reloading all three ONNX models (~34 MB) on every start.
- Added on-demand second-recognizer skipping for high-confidence pure Hangul/ASCII segments, line-level crop-hash caching, and scratch BGR buffer reuse in `PaddleOcrEngine`.
- Cached resolved game window `HWND` in `GameWindowLocator` (with `Win32Exception` protection for elevated processes) so 2–4 Hz polling no longer enumerates all desktop windows and processes on every frame.
- Cached the rendered layered bitmap in `TranslationOverlayForm` across fade steps instead of re-drawing the full GDI+ surface 16 times per message.
- Cached OpenAI-compatible 400/422 optional-parameter downgrades in `OpenAiCompatibleTranslationService` and `DeepSeekVisionOcrService`, and normalized `/chat/completions` base URLs.
- Removed ~2,700 lines of unused legacy WinForms UI (`SpatialWorkspace.cs`, `DesignControls.cs`, detached `MainForm` controls) and ~5.1 MB of doubly-packaged unused reference PNGs (`home-reference.png`, `voice-reference.png`).
- Hidden windows stop serializing and posting full UI snapshots; unchanged history rows are retained during unrelated state updates.

### Development

- Expanded automated self-test suite to **56 checks** covering delivery deadlines, cancellation recovery, short-line translation LRU cache, configurable non-DeepSeek Vision endpoints, OpenAI-compatible TTS client, hot-reloadable `custom_glossary.json`, Win32 global hotkey matching, and a textured game-HUD challenge-set CER/classification/HUD-leak gate.
- Main-window capture now uses the actual WebView2 renderer with isolated settings and browser data, exports layout/font evidence, and verifies closing with a pending UI-bound worker.

## [2.3.0] - 2026-08-26

### Added

- An opt-in `DeepSeek V4 Vision (experimental)` recognition mode. After explicit screenshot consent, only the user-selected crop is sent to `deepseek-v4-flash-vision-exp` for literal Korean/Chinese/English transcription; the existing local classification, terminology, translation, aggregation, and speech pipeline remains unchanged.
- Automatic per-frame fallback to bundled local PP-OCRv5 when a Vision request fails.
- A deterministic Vision post-processing layer that joins wrapped chat rows, rejects scrolled-off orphan fragments, repairs evidence-backed player separators, and confines fuzzy official-term correction to structured HUD/Ping fields.
- Official Riot Data Dragon `zh_TW` names for all 173 champions plus Traditional Chinese abilities, summoner spells, items, and runes. Regional aliases map to the same stable champion/term IDs as Korean, Simplified Chinese, and English.
- A local-only large-obstruction preflight that runs before JPEG encoding or any DeepSeek Vision request. Clearly covered frames are skipped without uploading.
- Constrained OCR near-miss recovery for official Ping/HUD phrases, a translation-time fuse that blocks shop/KDA/HUD leaks, session-locked champion names inside HUD bodies, and per-signal speech cooldowns.
- Simplified-Chinese HUD shares such as `使用了闪现`, `购买了控制守卫`, ASCII-comma caution pings, plating-turret marks, gold ticks, and first-blood/double-kill feed variants are classified locally instead of being spoken as teammate chat.
- Player flash-timer slang such as `1213mid`, `933 sup`, and `mid f on` is interpreted locally as “that lane used or still has Flash” instead of being read as a raw number plus role.
- Clicking an enemy item bar now speaks as “A said B bought [official item]” using the Data Dragon name, including smashed OCR such as `이텔리아주문포식자`.
- A named mutex so a second launch focuses the existing window instead of creating another tray icon.

### Changed

- Vision mode now classifies the local OCR first. Deterministic HUD/Ping/system lines skip the network; only unresolved player chat is sent to DeepSeek, and in-flight Vision work keeps only the latest frame. Uploads use JPEG at native crop size instead of an upscaled PNG.
- The API Key field is permanently password-masked, has no reveal control, and is cleared from the WebUI immediately after the save message is sent. Persistent storage remains Windows Credential Manager only.
- Settings schema is now `11` for the experimental recognition mode and explicit Vision screenshot consent. Existing users remain on local OCR with consent off.
- Chinese neural speech is voice-locked to Xiaoxiao. A transient failure skips the item and retries after a short cooldown instead of silently switching to another installed Chinese voice; English keeps its previous local fallback.
- Local history JSONL now records the actual recognition engine (`deepseek-v4-flash-vision-exp`, local OCR, or Vision fallback) so future A/B evaluations can distinguish pipelines.
- In Vision mode, bundled PP-OCRv5 runs first. DeepSeek is used only when player chat remains unresolved; local output still supplies geometry, colour, fallback, and constrained corroboration for champion/header/HUD fields. Free-form player text is never replaced from local OCR.
- Traditional Chinese Taiwan/Hong Kong/Macau client signals, HUD shares, objective notices, quest notices, kill-spree text, and item markers are normalized before deterministic classification instead of being sent to AI as player chat.
- The final speech gate now silences pure-number OCR, incomplete/low-information text, and Chinese translations that retain substantial Korean text. Local history now says “queued for speech” for spoken rows instead of the misleading “text only” label.

### Fixed

- Flash OCR near-misses such as `정멸`/`점렬`/`정렬`, control-ward purchases OCR'd as `져야 와드`, and `드레이크` respawn timers are classified as HUD instead of being spoken as invented champion names, surrenders, or item names.
- Unresolved smashed hero-plus-item OCR is silenced instead of being guessed by the translator.
- One-syllable Korean glossary entries such as `용` no longer match inside an unrelated word ending such as `세용`; legitimate phrase starts such as `용앞` remain supported.
- Regional and one-character OCR variants such as `犽宿`, `夢宿`, and `弗宿` resolve to the official Yasuo ID and are spoken as `亚索`, while `凱莎`, `烏迪爾`, `伊瑞莉雅`, and other `zh_TW` names resolve through the same catalog.
- Match-history timestamps/KDA, pure numbers, and known shop/stat labels no longer enter the player-chat path through a clock colon.
- Welcome and first-run guide screens advance automatically; the extra “click anywhere to continue” prompt is gone.

### Privacy

- Local OCR remains the default. Vision never runs until the user selects the experimental mode and consents to sending the selected crop.
- Accepted Vision uploads are JPEG of the selected region at native size. HUD-only frames stay local. The full screen is never sent.
- The API Key field stays password-masked with no reveal control, is cleared from the WebUI after save, and remains in Windows Credential Manager only.
- Release notes and packages contain no local evaluation captures, chat logs, annotations, machine paths, API keys, or personal test data.

## [2.2.0] - 2026-08-24

### Added

- A new light, single-page desktop interface based on the maintainer's Figma layout, with a product welcome screen on every launch and a one-time three-step introduction for first use.
- Eight complete light-interface palettes plus a custom colour picker. Cards, controls, sliders, and the native floating control share the selected accent and surface colours.
- Optional local translation-history saving. It is off by default and writes JSONL only under the current user's RiftLens local-data directory after the user enables it.
- Chinese and English interaction coverage for onboarding, palette changes, settings, history saving, and content-driven card layout.

### Changed

- The WebUI now fills the native window directly instead of nesting a second rounded page inside an outer canvas. Windows DWM owns the antialiased outer corners.
- The home screen combines API connection, voice controls, system information, translation history, and quick actions in one formal workspace. Detailed runtime and speech options remain in the settings popover.
- Chinese and English cards use content-driven heights instead of separate fixed row sizes; shorter Chinese copy no longer leaves large empty card areas, while longer English copy can grow without clipping.
- Settings and advanced settings close when the user clicks elsewhere in the application, while internal clicks and the colour picker remain usable.
- The floating control was simplified to pause/resume, volume, and drag. Its compact and expanded surfaces now follow the selected main-interface palette.
- The window close control honours “close to tray” directly, and the form-closing safeguard covers ordinary close paths without intercepting Windows shutdown or Task Manager termination.
- Settings schema is now `10` for onboarding state, interface palette, custom colour, and optional local-history saving.

### Fixed

- Removed the duplicate native loading page that appeared before the product-owned welcome screen.
- Removed jagged double rounding caused by combining a WinForms clipping region, DWM corners, and an inner WebUI radius.
- Fixed high-DPI clipping in the voice and system-information cards, long build metadata in the displayed version, compressed update buttons, and English text crowding.
- Fixed the floating volume row's vertical alignment, transparent-window percentage rendering, speaker/track collision, and duplicate action icons.
- Closing the WebUI window with close-to-tray enabled now hides the main window while keeping the process and tray entry alive.

### Privacy

- The pure-visual and BYOK boundaries are unchanged: no game-memory access, injection, packet capture, input simulation, automatic chat sending, bundled key, or key written to settings/README.
- Release notes and packages contain no local evaluation captures, chat logs, annotations, machine paths, API keys, or personal test data.

## [2.1.0] - 2026-08-18

Implementation brief: `docs/2.1-PLAN.md`.

### Added

- Window-relative capture boxes. If the League client is visible, the box is stored as fractions of that client area and resolved again on each capture.
- Real default presets for in-game chat, champion select, and a bottom subtitle band.
- Overlay control actions for pause, mute, and reselect while the pill is expanded.
- A one-line “text only” reason on the overlay and in the latest-result status when speech is refused.
- One extra aggregation wait when the last OCR line looks incomplete.
- A user-triggered redacted diagnostic export. It stays in memory until explicitly saved, contains no screenshots or API key, and replaces recognized player IDs with session aliases.
- An opt-in, local-only real-evaluation capture mode for future maintainer testing. It is off by default, shows a privacy warning, records only the selected region, and never uploads automatically.

### Changed

- The launcher WebUI stays on the 2.0 visual. 2.1 is the capture, translation, speech, and overlay pipeline.
- Settings schema is now `9`. Empty name-only presets are replaced with the real default ratios.
- The translation model is asked only for `displayLines` and a toxicity flag. Spoken text, intent, priority, and the speak/silence decision are assembled locally, then rechecked by `TranslationSemanticGuard` and `FinalSpeechPolicy`.
- Diagnostics and the honest local-build version control live on the Settings page.
- Fixed-format Korean, Chinese, and English Ping/HUD messages are classified locally before free-form AI translation, including ability and summoner-spell markers, health/mana shares, item-gold needs, ward states, objective respawn timers, and common tactical signals.
- System-speech switches now describe map objectives and structures, wellness reminders, and match-flow/system notices more precisely. Player-authored chat remains translated by default.
- Cross-frame deduplication uses a stable event key with limited OCR tolerance while preserving genuinely repeated Pings.
- ONNX Runtime keeps CPU memory-arena reuse but disables fixed-shape memory patterns to reduce retained memory across variable chat crops.

### Fixed

- Long-match `minutes:seconds` timestamps, full-width punctuation, missing brackets, and limited OCR damage no longer let the clock colon become a false player/content separator.
- Tactical signals and HUD shares no longer use “teammate says” wording. Known initiators mark/request/signal; unattributed game text uses passive wording.
- A final speech policy rechecks the latest category switches and blocks fixed HUD/system text that accidentally reaches the free-chat path.
- A bare `champion + R/Q/W/E` marker stays a marker instead of becoming an unsupported cooldown or “ability used” claim.
- Residual timestamps and player IDs are removed before speech; fixed countdown separators are no longer read as negative numbers.

### Evaluation

- The same captured real-use session was replayed before and after the routing changes. Timestamp-prefix recall moved from `3.95%` to about `99.2%` (`+95.3` percentage points).
- Against 141 manually reviewed labels from that same session, message-routing agreement moved from `36.88%` to `141/141`. All 24 observed problematic speech cases in the session are now covered by deterministic routing and the final speech gate.
- On the same local screenshot probe, working set moved from about `250.28 MB` to `183.00 MB` (about `27%` lower), private memory from `249.67 MB` to `165.17 MB` (about `34%` lower), and OCR P50 from `1064.16 ms` to `1051.06 ms` (no measured slowdown).
- These are local, single-session replay results—not a general accuracy promise. Raw captures, chat logs, annotations, replay outputs, local paths, and FPS/frametime measurements are not included in the repository. OCR recognition quality itself was not the primary change in this pass.

## [2.0.0] - 2026-07-26

### Added

- Chinese and English desktop interface with shared output-language behavior.
- User-selected recognition and translation display regions.
- Bundled PP-OCRv5 Mobile text detection plus Korean-English and Chinese-English recognition through CPU-only ONNX Runtime.
- Word-segment, confidence, and Unicode-script-aware fusion for Korean, Chinese, and English in the same screenshot or line, with the prior Korean-English Tesseract engine retained as a local fallback.
- Rolling-chat deduplication, partial-line filtering, timestamp cleanup, and stable-frame OCR.
- Structure-first, colour-assisted local classification for player chat, tactical signals, kill events, neutral objectives, client/wellness reminders, other system notices, and unknown text.
- Independent safe-by-default switches for each optional system-message category; player chat remains always translated.
- Urgent, key, and neutral player-speech switches, with urgent warnings able to pre-empt lower-priority audio while timestamps, player IDs, and pure abuse remain silent.
- Per-speaker turn aggregation with one-to-one literal display translations for consecutive messages.
- A lightweight semantic event layer for LoL markers, status shares, cooldowns, requests, plans, warnings, and explicit actions.
- Deterministic Korean, Chinese, and English handling for player-prefixed Ping/HUD messages before they can enter free-form AI chat interpretation.
- Local AI-summary validation for exact evidence fragments, numbers, negation, countdowns, and ongoing-action claims; unsupported narration is silenced while literal overlay text remains available.
- Per-session player-ID-to-champion learning: only official champion-name matches vote, a repeated majority locks the pairing, and later OCR fluctuations are corrected locally.
- Embedded Data Dragon 16.14.1 Korean/Chinese/English alignment for 1,400+ champion abilities, summoner spells, items, and runes, plus common player shorthand.
- OpenAI-compatible translation with DeepSeek defaults and BYOK credential storage.
- Chinese Xiaoxiao and English Jenny online neural speech with local Windows fallback.
- Anti-aliased layered translation and control overlays, a fixed-size custom translation region, speaker-grouped line layout, a 7-second display duration, and a draggable expanded control.
- A new AI-generated cyan/blue/violet/pink lens mark with dedicated 16-256 px Windows icon frames.
- Session-only translation history with separate OCR and translation columns.
- Automated core regression checks and bilingual WebUI interaction tests.

### Fixed

- HUD separators such as `Flash - 20s` are treated as separators rather than negative signs.
- Objective or enemy-status pings are no longer promoted into claims that a teammate is actively taking an objective or performing another action without explicit text evidence.
- Player-authored sentences that merely mention retreat, objectives, or other tactical words remain in the normal player-chat path unless they match a deterministic Ping/HUD form.

### Security

- API keys are stored in Windows Credential Manager rather than settings JSON.
- Screenshot processing stays in local memory; only classified text crosses the translation network boundary.

## Release policy

RiftLens 2.3.0 is the current public MVP release. Local OCR remains the default; DeepSeek V4 Vision is an opt-in experiment. The package passes the repository's automated Windows checks, but it remains a personal early-stage project: real-match OCR, client wording, antivirus reputation, and unusual Windows/HUD configurations will continue to need community testing.
