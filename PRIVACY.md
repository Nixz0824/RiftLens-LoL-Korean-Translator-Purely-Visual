# RiftLens 隐私说明 / Privacy Notice

[简体中文](#简体中文) · [English](#english)

## 简体中文

### 核心原则

RiftLens 采用数据最小化设计。默认“本地 OCR”模式下，框选区域截图只在本机内存中短暂存在，用于画面变化检测和应用内置的 PaddleOCRv5/ONNX Runtime 识别；必要时会在本机回退到 Tesseract。只有用户主动选择 DeepSeek V4 Vision 实验模式并明确同意后，框选区域裁剪图才会发送给 DeepSeek；不会发送全屏。

### 数据清单

| 数据 | 如何处理 |
| --- | --- |
| 屏幕截图 | 本地 OCR 模式下仅在本机内存处理。用户主动选择并同意 DeepSeek V4 Vision 实验模式后，发生稳定画面变化且本地无法单独完成玩家聊天识别时，会把框选区域 JPEG（原始尺寸）发送给用户配置的 DeepSeek API；纯 HUD 帧留在本地，不会发送全屏。另只有用户主动开启“真实评估记录”时才写入所选本机文件夹 |
| OCR 原文与玩家标签 | 默认「本地免 Key 模式」优先在本机完成高频战术词组、英雄名与词典翻译；仅当存在未解析的自由长句时，优先探测本机 Ollama（`127.0.0.1:11434`，不离开本机），无本机模型时才会走英雄名锁定的免 Key 轻译回退（断网自动降级纯本地）。切换至「自定义 API 模式」后，新内容会发送到用户配置的 OpenAI 兼容翻译地址 |
| 英雄命中与摘要偏好 | 与文本一同发送，用于名称对齐、目标语言和播报策略 |
| AI 生成的播报文字 | **默认 100% 离线在本机通过 Windows 官方 OneCore 语音接口合成**，不向任何外部服务器发送播报文本；仅在用户显式配置了自定义 OpenAI 兼容 TTS 地址（如硅基流动 CosyVoice2，或指向 `127.0.0.1` 的本机 `Kokoro-FastAPI` / `CosyVoice`）时发送到所配置的地址 |
| API Key | 仅保存于 Windows 凭据管理器，目标名为 `RiftLens/TranslationApi` |
| 普通设置与自定义词典 | 保存在 `%LOCALAPPDATA%\RiftLens\settings.json`（不含 API Key）；可选自定义黑话词典 `%LOCALAPPDATA%\RiftLens\custom_glossary.json` 仅在本机读取，不上传 |
| 翻译历史 | 默认仅保留在当前进程内存和界面中；用户主动开启“本地保存”后，JSONL 会写入 `%LOCALAPPDATA%\RiftLens\history`。文件可能包含玩家昵称、聊天原文与译文，不含 API Key，也不会自动上传 |
| 脱敏诊断记录 | 默认仅保存在内存；只有用户主动点击“导出诊断”才写入本地 JSON。不含截图、API Key，并用会话别名替换已识别的玩家 ID |
| 真实评估记录 | 默认关闭。用户确认隐私警告并选择文件夹后，保存框选区域原始截图、OCR、分类、实际译文与播报决策；可能包含玩家昵称和聊天，但不含 API Key、全屏截图、游戏内存或网络数据包，也不会自动上传 |

RiftLens 不包含遥测、广告 SDK、用户账号系统、服务端数据库或自动错误上报。网络失败只更新本地状态，不会在对局中反复弹窗。

### 第三方服务

- **翻译服务：** 默认「本地免 Key 模式」优先在本机完成 110+ 高频 LOL 战术短语/词典翻译和本机 Ollama（仅探测 `127.0.0.1:11434`）翻译；无本机大模型且遇自由韩文长句时，将英雄名占位后的单行文本发送至公开文档免费接口 MyMemory（`api.mymemory.translated.net`，断网则静默降级纯本地）。高级用户可切换至「自定义 API 模式」，一键选择国内直连的 DeepSeek（`deepseek-flash`）、硅基流动、智谱、阿里云百炼或任意 OpenAI 兼容服务。
- **实验视觉识别：** 仅在用户选择 Vision 模式并勾选截图发送同意后，框选区域 JPEG 才可能发送给用户配置的 OpenAI 兼容视觉模型（默认 `deepseek-flash`）。发送前先在本机执行保守的大面积遮挡检测，并且只有仍未解决的玩家聊天才上传；明确被不透明面板覆盖的帧、以及本地已能确定的 HUD/Ping 会直接跳过，不编码、不发起 Vision 请求。通过门控的裁剪图可能包含昵称、聊天和客户端界面，服务商还可能处理 IP、计费和请求元数据。相同裁剪图会同时在本机内存中运行内置 PP-OCRv5，用于行位置、文字颜色、受限字段校验和即时回退；本地辅助结果不会发送给新的第三方。
- **本地离线或自定义语音：** 默认内置语音完全通过本机 Windows 官方 OneCore 接口（`Windows.Media.SpeechSynthesis`）离线合成 WAV，**零联网请求、零 API Key**；仅当用户显式配置了云端自定义 TTS 地址（如硅基流动 `CosyVoice2-0.5B`）时，才会将自然化后的播报文本发送到该端点（若指向 `127.0.0.1` 的本机 `Kokoro-FastAPI` / `CosyVoice` 仍完全留在本地）。紧急提示音由本机内存直接合成正弦波，语音缓存仅驻留当前进程内存。
- **GitHub：** 只用于源码托管和可选下载，不是软件运行依赖。应用不会在后台连接 GitHub，除非未来的更新检查功能明确实现并由用户触发。

玩家昵称和聊天内容可能构成个人信息。录制、直播或分享界面截图前，请自行遮挡昵称、API 配置和聊天内容，并遵守所在地区法律及平台规则。

### 用户控制

- 暂停翻译会停止新的截图、OCR 和联网翻译请求；已经发出的单次请求返回后会被丢弃。
- 用户可随时切回“本地 OCR”或撤回 Vision 同意；之后新的框选截图不再发送给视觉模型。
- 关闭应用会清除当前会话的内存历史；已由用户主动开启本地保存而写入的 JSONL 文件会保留，直到用户自行删除。
- “导出诊断”只在用户选择保存位置后写入脱敏 JSON；分享前仍应自行检查聊天正文是否包含个人信息。
- “真实评估记录”与普通诊断不同：为了人工建立 OCR 标准答案，它会保存框选区域的原始裁剪图。停止翻译、手动停止记录或退出应用时会安全收尾；分享整个文件夹前必须检查并遮挡昵称和聊天内容。
- 删除 `%LOCALAPPDATA%\RiftLens\history` 可移除用户主动保存的本地翻译历史；分享这些文件前应检查并遮挡昵称和聊天内容。
- 删除 `%LOCALAPPDATA%\RiftLens\settings.json` 可移除本地设置。
- 可在 Windows 凭据管理器中删除 `RiftLens/TranslationApi` 以移除 API Key。

本说明描述当前源码版本。Fork 或修改版的维护者可能改变数据行为，用户应以实际发行者提供的说明和源码为准。

## English

### Core principle

RiftLens follows data minimization. In the default Local OCR mode, selected-region screenshots exist briefly in memory for change detection and bundled PaddleOCRv5/ONNX Runtime recognition, with an on-device Tesseract fallback. Only after the user selects DeepSeek V4 Vision experimental mode and explicitly consents may selected-region crops be sent to DeepSeek; the full screen is never sent.

### Data inventory

| Data | Handling |
| --- | --- |
| Screen captures | Processed in local memory in Local OCR mode. After the user selects and consents to DeepSeek V4 Vision experimental mode, a native-size JPEG of the selected crop may be sent to the configured DeepSeek API after a stable visual change when player chat is still unresolved; HUD-only frames stay local and the full screen is never sent. Only an explicitly started Real evaluation capture writes crops to a chosen local folder |
| OCR text and speaker labels | Default Built-in Local (Zero-Key) mode resolves tactical phrases, champions, and glossary terms on-device first; unresolved free-form chat probes localhost Ollama (`127.0.0.1:11434`, never leaving the PC) before using a hero-locked zero-key light fallback (degrading silently offline). Custom API mode sends classified lines to the user-configured OpenAI-compatible endpoint |
| Champion matches and summary preferences | Sent with text for name alignment, target language, and speech behavior |
| AI-generated spoken text | Synthesized **100% offline on-device via official Windows OneCore (`Windows.Media.SpeechSynthesis`) by default** — zero external network requests. Only sent externally if the user explicitly configures a cloud OpenAI-compatible `/audio/speech` endpoint (stays on-device for localhost `Kokoro-FastAPI` / `CosyVoice`) |
| API key | Stored only in Windows Credential Manager under `RiftLens/TranslationApi` |
| Ordinary settings & custom glossary | Stored in `%LOCALAPPDATA%\RiftLens\settings.json` (without the API key); optional `%LOCALAPPDATA%\RiftLens\custom_glossary.json` is read locally only and never uploaded |
| Translation history | Held in current-process memory and UI by default. If the user explicitly enables Local saving, JSONL is written under `%LOCALAPPDATA%\RiftLens\history`. Files may contain player names, source chat, and translations; they exclude the API key and are never uploaded automatically |
| Redacted diagnostic trace | Held in memory by default and written to local JSON only when the user selects Export diagnostics. It excludes screenshots and API keys and replaces recognized player IDs with session aliases |
| Real evaluation capture | Off by default. After a privacy warning and folder selection, it stores original selected-region crops, OCR, classifications, actual translations, and speech decisions. It may contain player names and chat, but never an API key, full-screen capture, game-memory data, or packets, and is never uploaded automatically |

RiftLens has no telemetry, advertising SDK, account system, backend database, or automatic crash reporting. Network failures update local status without repeatedly interrupting a match.

### Third-party services

- **Translation:** Default Built-in Local mode prioritizes on-device phrase/glossary translation (110+ Korean LoL callouts) and localhost Ollama (`127.0.0.1:11434`), using the documented public MyMemory API (`api.mymemory.translated.net`) with hero locking only for unresolved free-form lines when no local LLM is running. Advanced users may switch to Custom API mode with DeepSeek (`deepseek-flash`), SiliconFlow, Zhipu, DashScope, or any OpenAI-compatible provider under that provider's policy.
- **Experimental vision recognition:** only after the user selects Vision mode and checks screenshot consent may a selected-crop JPEG be sent to the user's configured OpenAI-compatible Vision model (default `deepseek-flash`). A conservative local large-obstruction check runs first, and only unresolved player chat is uploaded; a crop clearly covered by an opaque panel, or a frame that local OCR already classified as HUD/Ping, is skipped before encoding and before any Vision request. Accepted crops may contain player names, chat, and client UI, while the provider may also process IP address, billing, and request metadata. The same crop is processed in local memory by bundled PP-OCRv5 for line geometry, text colour, constrained field corroboration, and immediate fallback; that local evidence is not sent to another provider.
- **Local offline or custom speech:** Default speech runs 100% offline via the official Windows OneCore API (`Windows.Media.SpeechSynthesis`), sending nothing over the network. Only if the user configures an external `/audio/speech` endpoint (such as SiliconFlow `CosyVoice2-0.5B`) is the naturalized spoken summary sent there (localhost `Kokoro-FastAPI` / `CosyVoice` on `127.0.0.1` remains entirely on-device). Urgent chimes are synthesized in-memory and cached audio lives only in process RAM.
- **GitHub:** source hosting and optional downloads only. GitHub is not required at runtime. The application does not contact GitHub in the background unless a future, user-triggered update check is explicitly implemented.

Player names and chat may be personal data. Redact names, API configuration, and chat before sharing screenshots, and follow applicable law and platform rules.

### User controls

- Pausing stops new capture, OCR, and translation requests. A response from an already-sent request is discarded.
- The user can switch back to Local OCR or withdraw Vision consent at any time; new selected-region crops are no longer sent to the vision model afterwards.
- Closing the app clears in-memory session history. JSONL files written after the user explicitly enables local saving remain until the user deletes them.
- Export diagnostics writes a redacted JSON file only after the user chooses a save location. Review chat content for personal information before sharing it.
- Real evaluation capture is intentionally different from ordinary diagnostics: it retains original selected-region crops so OCR ground truth can be annotated. It is finalized when capture is stopped, translation is stopped, or the app exits. Review and redact names and chat before sharing the folder.
- Delete `%LOCALAPPDATA%\RiftLens\history` to remove locally saved translation history. Review and redact names and chat before sharing these files.
- Delete `%LOCALAPPDATA%\RiftLens\settings.json` to remove local settings.
- Delete `RiftLens/TranslationApi` in Windows Credential Manager to remove the API key.

This notice describes the current source version. Forks may change data behavior; rely on the actual distributor's notice and source code.
