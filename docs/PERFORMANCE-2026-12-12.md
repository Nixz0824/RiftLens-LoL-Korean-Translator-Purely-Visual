# 性能与质量评估记录 · 2026-12-12（v2.4.0）

本轮围绕本地 OCR 推理、每帧前置门控、窗口采集、高频短句翻译缓存、语音合成缓存与可靠性进行了端到端优化，并新增挑战集字符错误率（CER）与 HUD 零泄漏自动化门禁。

## 关键优化项

- **本地 OCR 引擎**（`PaddleOcrEngine`、`OcrColorAnalyzer`）：
  - 整帧仅执行一次 BGR 读取（原生支持 24bpp/32bpp，不再逐行 `bitmap.Clone`）；
  - 预计算 256 项检测/识别归一化 LUT；`SegmentWords` 用 `stackalloc int[256]` 直方图替代 `List + LINQ + Sort` 计算中位数，并将列占据阈值调整为 `Floor(height * 0.06)` 修复大字号韩文细横笔画被劈裂问题；
  - `OcrColorAnalyzer.AnalyzeBgr` 直接切片读取整帧 BGR 缓冲，消除逐行 `LockBits` 与 `byte[]` 分配；
  - ONNX Runtime 采用适度多核（`Math.Clamp(ProcessorCount / 4, 2, 3)`）并关闭自旋忙等（`session.intra_op.allow_spinning = "0"`），行级裁剪缓存扩容至 64 条。
- **每帧前置门控**（`ImageChangeDetector`、`VisionUploadGuard`）：
  - 移除每帧新建 GDI+ `Bitmap` / `Graphics` 与大数组，改为按采样行直接拷贝 + `stackalloc` 512 桶量化与连通域 BFS。
- **窗口采集**（`ScreenCaptureService`、`GameWindowLocator`）：
  - 改为 `Format24bppRgb` 直采，省去 OCR 前置 32→24bpp 像素格式转换；绑定游戏窗口时优先 `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` 定向采集并自动检测全黑帧降级回退。
- **网络与缓存**（`OpenAiCompatibleTranslationService`、`DeepSeekVisionOcrService`、`NaturalSpeechService`、`EdgeNeuralSpeechClient`）：
  - 文本翻译与 Vision 统一启用 `SocketsHttpHandler` 连接池与 GZip/Deflate 压缩；静态缓存 JPEG 编码器；
  - 新增 128 条单行高频短句翻译 LRU 缓存（命中后重新绑定当前发言人并执行 `LocalSpeechPlanner`）；
  - `NaturalSpeechService` 新增 64 条 / 6 MB 音频 LRU 缓存（离线冷却期内命中仍可本地直出）；Edge TTS 新增 403 `Date` 响应头时钟偏移自校准、1 次重试与 `ArrayPool` 零逐帧分配接收。

## 优化前后同机对比（.NET 10 Release）

测试文件：
- 热态 OCR：`artifacts/performance/baseline-2026-12-12.json` → `artifacts/performance/after-2026-12-12.json`
- 全链路冷态/滚动/门控/翻译：`artifacts/performance/full-before-2026-12-12.json` → `artifacts/performance/full-after-2026-12-12.json`
- 挑战集准确率：`artifacts/performance/accuracy-2026-12-12.json`

### 1. 热态 OCR（`--benchmark-ocr`，12 次迭代，命中行缓存）

| 样本 | 优化前 P50 | 优化后 P50 | 延迟降幅 | 优化前均值 CPU | 优化后均值 CPU | CPU 变化 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 三行韩中英混排 | 29.04 ms | **12.43 ms** | **-57.2%（2.34×）** | 35.16 ms | **27.34 ms** | **-22.2%** |
| 四行小字号韩文 | 36.26 ms | **15.46 ms** | **-57.4%（2.35×）** | 39.06 ms | **22.14 ms** | **-43.3%** |
| 八行密集混排 | 54.11 ms | **22.29 ms** | **-58.8%（2.43×）** | 62.50 ms | **48.18 ms** | **-22.9%** |

### 2. 冷态与滚动 OCR（`--benchmark-all`，每帧均为全新未缓存时间戳行）

| 样本 | 优化前 P50 | 优化后 P50 | 延迟降幅 | 优化前每帧分配 | 优化后每帧分配 | 分配降幅 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 冷态 · 三行混排 | 122.07 ms | **71.89 ms** | **-41.1%** | 110.5 KB | **36.1 KB** | **-67.3%** |
| 冷态 · 四行小字韩文 | 179.38 ms | **93.70 ms** | **-47.8%** | 164.8 KB | **86.1 KB** | **-47.7%** |
| 冷态 · 八行密集混排 | 287.94 ms | **157.34 ms** | **-45.4%** | 313.2 KB | **112.8 KB** | **-64.0%** |
| 模拟滚动（4 旧 + 1 新） | 181.66 ms | **138.38 ms** | **-23.8%** | 114.1 KB | **42.1 KB** | **-63.1%** |

### 3. 前置门控与高频短句翻译

| 组件 / 场景 | 指标 | 优化前 | 优化后 | 提升幅度 |
| --- | --- | ---: | ---: | ---: |
| `ImageChangeDetector`（200 帧） | 单帧耗时 / 托管分配 | 114.8 μs / 7,872 B | **26.7 μs / 48 B** | **4.30×（-76.7%）** / **-99.4%** |
| `VisionUploadGuard`（200 帧） | 单帧耗时 / 托管分配 | 321.5 μs / 13,704 B | **29.1 μs / 96 B** | **11.05×（-90.9%）** / **-99.3%** |
| 高频短句翻译（10 请求 / 4 短语，80 ms RTT） | 实际联网次数 / 平均耗时 | 10 次 / 94.2 ms | **4 次 / 37.8 ms** | **API 调用 -60.0%** / **2.49×** |

### 4. 挑战集准确率与分类安全门禁（`--eval-accuracy`）

在模拟深色半透明地形纹理、青/白/黄/红多色文字、韩中英混排、HUD 信号与击杀/推塔通知混杂的 3 组挑战帧上实测：
- **平均字符错误率（Mean CER）**：`1.35%`（`0.0135`）
- **消息分类准确率**：`90.0%`
- **HUD/系统消息误入玩家聊天泄漏率**：`0.0%`（0 泄漏）
- **单帧识别 P50 / Max 延迟**：`110.99 ms` / `117.12 ms`

## 复现命令

```powershell
dotnet build RiftLens.SelfTest/RiftLens.SelfTest.csproj -c Release --no-restore --nologo
dotnet run --project RiftLens.SelfTest -c Release --no-build --no-restore
dotnet run --project RiftLens.SelfTest -c Release --no-build --no-restore -- --benchmark-ocr artifacts/performance/after-2026-12-12.json 12
dotnet run --project RiftLens.SelfTest -c Release --no-build --no-restore -- --benchmark-all artifacts/performance/full-after-2026-12-12.json 8
dotnet run --project RiftLens.SelfTest -c Release --no-build --no-restore -- --eval-accuracy artifacts/performance/accuracy-2026-12-12.json
node RiftLens.SelfTest/webui-interaction-test.js
```
