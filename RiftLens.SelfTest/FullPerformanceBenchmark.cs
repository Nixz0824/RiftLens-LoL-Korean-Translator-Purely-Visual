using System.Diagnostics;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Net;
using System.Text;
using System.Text.Json;
using RiftLens.Models;
using RiftLens.Services;

internal static class FullPerformanceBenchmark
{
    public static async Task RunAsync(string outputPath, int iterations = 10)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        using var ocr = new BundledOcrService(Path.Combine(root, ".tools", "ocr-benchmark-models"));
        ocr.WarmUp();

        var coldSamples = new[]
        {
            new ColdCase("mixed-three-lines", 860, 150, 19, new[]
            {
                "아리: mid 来一下",
                "레오나: 탑 조심, dragon 先看视野",
                "Jinx: 용 앞 vision 先做"
            }),
            new ColdCase("small-korean-four-lines", 760, 150, 15, new[]
            {
                "레오나: 탑 합류 좀, 상대 정글 조심해",
                "아리: 미드 밀고 바텀 로밍 갈게요",
                "징크스: 용 앞 시야 먼저 잡아 주세요",
                "쓰레쉬: 점멸 빠졌어요 후퇴하세요"
            }),
            new ColdCase("dense-mixed-eight-lines", 960, 300, 18, new[]
            {
                "아리: mid 来一下",
                "레오나: 탑 조심, dragon 先看视野",
                "Jinx: 용 앞 vision 先做",
                "쓰레쉬: 점멸 빠졌어요 후퇴하세요",
                "PlayerOne: careful jungle",
                "아리: 미드 밀고 바텀 로밍 갈게요",
                "레오나: 탑 합류 좀",
                "징크스: 용 앞 시야 먼저 잡아 주세요"
            })
        };

        // 1. Cold OCR (every iteration alters each line's timestamp prefix so every line misses cache)
        var coldRows = new List<object>();
        using var process = Process.GetCurrentProcess();
        foreach (var sample in coldSamples)
        {
            // Warm once on shape
            using (var warmup = RenderChat(sample.Width, sample.Height, sample.FontSize,
                sample.Lines.Select((l, idx) => $"[00:{10 + idx:00}] {l}").ToArray()))
            {
                await ocr.RecognizeDetailedAsync(warmup, CancellationToken.None);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            var elapsed = new List<double>();
            var allocated = new List<long>();
            var cers = new List<double>();
            var collectionsBefore = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
            var cpuBefore = process.TotalProcessorTime;
            string? sampleOutput = null;

            for (var i = 0; i < iterations; i++)
            {
                var prefixed = sample.Lines
                    .Select((line, idx) => $"[{10 + i:00}:{20 + idx:00}] {line}")
                    .ToArray();
                using var bitmap = RenderChat(sample.Width, sample.Height, sample.FontSize, prefixed);
                var before = GC.GetTotalAllocatedBytes(precise: true);
                var timer = Stopwatch.StartNew();
                var document = await ocr.RecognizeDetailedAsync(bitmap, CancellationToken.None);
                timer.Stop();
                allocated.Add(GC.GetTotalAllocatedBytes(precise: true) - before);
                elapsed.Add(timer.Elapsed.TotalMilliseconds);
                var expected = NormalizeForCer(string.Join(" ", prefixed));
                var actual = NormalizeForCer(document.RawText);
                cers.Add(ComputeCer(expected, actual));
                sampleOutput ??= document.RawText;
            }

            var cpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds / iterations;
            var sorted = elapsed.Order().ToArray();
            var row = new
            {
                sample.Name,
                iterations,
                p50Ms = Math.Round(sorted[(sorted.Length - 1) / 2], 2),
                p95Ms = Math.Round(sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1], 2),
                meanMs = Math.Round(elapsed.Average(), 2),
                meanAllocatedBytes = Math.Round(allocated.Average()),
                meanCpuMs = Math.Round(cpuMs, 2),
                meanCer = Math.Round(cers.Average(), 4),
                gcCollections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - collectionsBefore[i]).ToArray(),
                sampleOutput
            };
            coldRows.Add(row);
            Console.WriteLine("COLD_OCR " + JsonSerializer.Serialize(row));
        }

        // 2. Realistic scrolling chat (4 existing lines shift up, 1 new line enters at bottom)
        var scrollLines = new[]
        {
            "레오나: 탑 합류 좀, 상대 정글 조심해",
            "아리: 미드 밀고 바텀 로밍 갈게요",
            "징크스: 용 앞 시야 먼저 잡아 주세요",
            "쓰레쉬: 점멸 빠졌어요 후퇴하세요",
            "아리: mid 来一下",
            "Jinx: 용 앞 vision 先做",
            "PlayerOne: careful jungle",
            "레오나: 탑 조심, dragon 先看视野",
            "쓰레쉬: 바론 시야 체크해요",
            "징크스: 미드 푸쉬하고 용 갑시다",
            "아리: 궁 쿨 20초 남았어요",
            "레오나: 점화 빠짐 싸워도 됨",
            "PlayerOne: bot no flash 1230",
            "쓰레쉬: 탑 텔포 체크해 주세요",
            "징크스: 집 갔다 올게요"
        };
        using (var warmupScroll = RenderChat(800, 185, 16, scrollLines.Take(5).ToArray()))
        {
            await ocr.RecognizeDetailedAsync(warmupScroll, CancellationToken.None);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var scrollElapsed = new List<double>();
        var scrollAllocated = new List<long>();
        for (var i = 1; i <= 10; i++)
        {
            var window = scrollLines.Skip(i).Take(5).ToArray();
            using var bitmap = RenderChat(800, 185, 16, window);
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var timer = Stopwatch.StartNew();
            await ocr.RecognizeDetailedAsync(bitmap, CancellationToken.None);
            timer.Stop();
            scrollAllocated.Add(GC.GetTotalAllocatedBytes(precise: true) - before);
            scrollElapsed.Add(timer.Elapsed.TotalMilliseconds);
        }
        var scrollSorted = scrollElapsed.Order().ToArray();
        var scrollResult = new
        {
            p50Ms = Math.Round(scrollSorted[(scrollSorted.Length - 1) / 2], 2),
            p95Ms = Math.Round(scrollSorted[(int)Math.Ceiling(scrollSorted.Length * 0.95) - 1], 2),
            meanMs = Math.Round(scrollElapsed.Average(), 2),
            meanAllocatedBytes = Math.Round(scrollAllocated.Average())
        };
        Console.WriteLine("SCROLL_OCR " + JsonSerializer.Serialize(scrollResult));

        // 3. Preflight: ImageChangeDetector & VisionUploadGuard (200 iterations on 440x260)
        using var frameA = RenderChat(440, 260, 16, new[] { "아리: mid 来一下", "레오나: 탑 조심" });
        using var frameB = RenderChat(440, 260, 16, new[] { "아리: mid 来一下", "레오나: 탑 조심", "Jinx: 용 앞 시야" });
        using var frameBlocked = new Bitmap(440, 260, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(frameBlocked))
        {
            g.Clear(Color.FromArgb(40, 42, 48));
        }

        var detector = new ImageChangeDetector();
        detector.HasMeaningfulChange(frameA, 0.035);
        detector.HasMeaningfulChange(frameB, 0.035);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        const int preflightIterations = 200;
        var changeAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
        var changeTimer = Stopwatch.StartNew();
        var changeTrueCount = 0;
        for (var i = 0; i < preflightIterations; i++)
        {
            if (detector.HasMeaningfulChange((i & 1) == 0 ? frameA : frameB, 0.035))
            {
                changeTrueCount++;
            }
        }
        changeTimer.Stop();
        var changeAllocPerFrame = (GC.GetTotalAllocatedBytes(precise: true) - changeAllocBefore) / (double)preflightIterations;
        var changeResult = new
        {
            iterations = preflightIterations,
            meanUs = Math.Round(changeTimer.Elapsed.TotalMicroseconds / preflightIterations, 1),
            meanAllocatedBytes = Math.Round(changeAllocPerFrame, 1),
            changeDetectedCount = changeTrueCount
        };
        Console.WriteLine("CHANGE_DETECTOR " + JsonSerializer.Serialize(changeResult));

        // VisionUploadGuard warmup + bench
        _ = VisionUploadGuard.Evaluate(frameA);
        _ = VisionUploadGuard.Evaluate(frameBlocked);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var guardAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
        var guardTimer = Stopwatch.StartNew();
        var blockedCount = 0;
        for (var i = 0; i < preflightIterations; i++)
        {
            if (VisionUploadGuard.Evaluate((i & 1) == 0 ? frameA : frameBlocked).ShouldBlock)
            {
                blockedCount++;
            }
        }
        guardTimer.Stop();
        var guardAllocPerFrame = (GC.GetTotalAllocatedBytes(precise: true) - guardAllocBefore) / (double)preflightIterations;
        var guardResult = new
        {
            iterations = preflightIterations,
            meanUs = Math.Round(guardTimer.Elapsed.TotalMicroseconds / preflightIterations, 1),
            meanAllocatedBytes = Math.Round(guardAllocPerFrame, 1),
            blockedCount
        };
        Console.WriteLine("VISION_GUARD " + JsonSerializer.Serialize(guardResult));

        // 4. Recurring short-chat translation workload (10 calls across 4 distinct short phrases with 80ms simulated RTT)
        var translationHttpCalls = 0;
        using var mockHandler = new SimulatedTranslationHandler(() =>
        {
            Interlocked.Increment(ref translationHttpCalls);
        }, simulatedDelayMs: 80);
        using var translator = new OpenAiCompatibleTranslationService(
            "https://api.deepseek.com",
            "deepseek-v4-flash",
            "test-key",
            mockHandler);
        var recurringPhrases = new[] { "mid f", "jg diff", "용", "mid f", "gg", "mid f", "jg diff", "용", "gg", "mid f" };
        var transTimer = Stopwatch.StartNew();
        foreach (var phrase in recurringPhrases)
        {
            await translator.TranslateAsync(new TranslationRequest(
                Lines: new[] { phrase },
                Heroes: Array.Empty<HeroMention>(),
                FilterLevel: SpeechFilterLevel.Standard,
                MaxSummaryChars: 64,
                SpeakerLabel: "阿狸",
                KeepEmotion: true,
                Language: AppLanguage.Chinese), CancellationToken.None);
        }
        transTimer.Stop();
        var translationResult = new
        {
            totalRequests = recurringPhrases.Length,
            distinctPhrases = recurringPhrases.Distinct().Count(),
            actualNetworkCalls = translationHttpCalls,
            totalElapsedMs = Math.Round(transTimer.Elapsed.TotalMilliseconds, 1),
            meanMs = Math.Round(transTimer.Elapsed.TotalMilliseconds / recurringPhrases.Length, 1)
        };
        Console.WriteLine("TRANSLATION_WORKLOAD " + JsonSerializer.Serialize(translationResult));

        // 5. Recurring TTS callouts workload (8 calls across 3 distinct phrases with 50ms simulated synthesis)
        var synthCalls = 0;
        var speechPhrases = new[] { "中路交闪", "辅助没闪", "小心敌方打野", "中路交闪", "辅助没闪", "中路交闪", "小心敌方打野", "中路交闪" };
        var synthTimer = Stopwatch.StartNew();
        using (var speech = new NaturalSpeechService(new SimulatedSynthesizer(() => Interlocked.Increment(ref synthCalls), delayMs: 50)))
        {
            var done = new CountdownEvent(speechPhrases.Length);
            foreach (var phrase in speechPhrases)
            {
                speech.Enqueue(
                    phrase,
                    volume: 0,
                    rate: 1,
                    expiresAfterMs: 8000,
                    preferNeural: true,
                    isTactical: false,
                    language: AppLanguage.Chinese,
                    priority: 1,
                    canSpeak: () =>
                    {
                        if (done.CurrentCount > 0) done.Signal();
                        return true;
                    });
                await Task.Delay(75);
            }
            done.Wait(TimeSpan.FromSeconds(5));
            await Task.Delay(150);
        }
        synthTimer.Stop();
        var ttsResult = new
        {
            totalUtterances = speechPhrases.Length,
            distinctPhrases = speechPhrases.Distinct().Count(),
            actualSynthesisCalls = synthCalls
        };
        Console.WriteLine("TTS_WORKLOAD " + JsonSerializer.Serialize(ttsResult));

        var fullOutputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        await File.WriteAllTextAsync(fullOutputPath, JsonSerializer.Serialize(new
        {
            measuredAt = DateTimeOffset.Now,
            runtime = Environment.Version.ToString(),
            processorCount = Environment.ProcessorCount,
            coldOcr = coldRows,
            scrollingOcr = scrollResult,
            imageChangeDetector = changeResult,
            visionUploadGuard = guardResult,
            translationWorkload = translationResult,
            ttsWorkload = ttsResult
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static Bitmap RenderChat(int width, int height, int fontSize, string[] lines)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Malgun Gothic", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        graphics.Clear(Color.FromArgb(35, 43, 54));
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        for (var index = 0; index < lines.Length; index++)
        {
            var y = 13 + index * 32;
            graphics.DrawString(lines[index], font, Brushes.Black, 17, y + 1);
            graphics.DrawString(lines[index], font, Brushes.WhiteSmoke, 16, y);
        }
        return bitmap;
    }

    private static string NormalizeForCer(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }
        return sb.ToString();
    }

    private static double ComputeCer(string expected, string actual)
    {
        if (expected.Length == 0) return actual.Length == 0 ? 0 : 1;
        var prev = new int[actual.Length + 1];
        var curr = new int[actual.Length + 1];
        for (var j = 0; j <= actual.Length; j++) prev[j] = j;
        for (var i = 1; i <= expected.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= actual.Length; j++)
            {
                var cost = expected[i - 1] == actual[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(prev[j] + 1, curr[j - 1] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[actual.Length] / (double)expected.Length;
    }

    private sealed record ColdCase(string Name, int Width, int Height, int FontSize, string[] Lines);

    private sealed class SimulatedTranslationHandler : HttpMessageHandler
    {
        private readonly Action _onCall;
        private readonly int _delayMs;

        public SimulatedTranslationHandler(Action onCall, int simulatedDelayMs)
        {
            _onCall = onCall;
            _delayMs = simulatedDelayMs;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _onCall();
            await Task.Delay(_delayMs, cancellationToken);
            var json = """
                {
                  "choices": [
                    {
                      "finish_reason": "stop",
                      "message": {
                        "content": "{\"displayLines\":[{\"id\":\"line-1\",\"translation\":\"中路没闪\"}],\"toxicityFiltered\":false}"
                      }
                    }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class SimulatedSynthesizer : ISpeechSynthesizer
    {
        private readonly Action _onCall;
        private readonly int _delayMs;

        public SimulatedSynthesizer(Action onCall, int delayMs)
        {
            _onCall = onCall;
            _delayMs = delayMs;
        }

        public async Task<byte[]> SynthesizeAsync(string text, int ratePercent, AppLanguage language, CancellationToken cancellationToken)
        {
            _onCall();
            await Task.Delay(_delayMs, cancellationToken);
            // Return invalid/tiny bytes so PlayMp3 exits cleanly without touching real audio hardware in headless runs.
            return new byte[] { 0xFF, 0xFB, 0x90, 0x00 };
        }
    }
}
