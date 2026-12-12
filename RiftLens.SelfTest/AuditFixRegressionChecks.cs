using System.Net;
using System.Text;
using System.Text.Json;
using RiftLens.Models;
using RiftLens.Services;

internal static class AuditFixRegressionChecks
{
    public static Task ChangeOnlyDisabledAlwaysDetectsChangeAsync()
    {
        var detector = new ImageChangeDetector();
        using var bitmap = new Bitmap(120, 40);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(20, 24, 30));
        }

        Require(detector.HasMeaningfulChange(bitmap, 0.035), "Initial frame should always trigger baseline.");
        Require(!detector.HasMeaningfulChange(bitmap, 0.035), "Identical frame should not trigger when ChangeOnly is enabled.");
        Require(detector.HasMeaningfulChange(bitmap, 0), "Identical frame must still trigger when ChangeThreshold <= 0 (ChangeOnly disabled).");
        return Task.CompletedTask;
    }

    public static Task VisionPeekDoesNotPoisonDeduplicatorAsync()
    {
        var deduplicator = new MessageDeduplicator();
        // Establish baseline with an existing message.
        Require(deduplicator.FindNewLineResults("레오나: 탑 조심").Count == 0, "First frame should only establish baseline.");

        // Local OCR previews a new frame without committing so Vision remains authoritative.
        var localPreview = deduplicator.PeekNewLineResults("레오나: 탑 조심\n아리: 미드 밀고 갈게");
        Require(localPreview.Count == 1 && localPreview[0].NormalizedText.Contains("미드 밀고 갈게"),
            "Peek did not detect the new line.");

        // Vision returns the same or slightly corrected line and commits cleanly.
        var visionCommitted = deduplicator.FindNewLineResults("레오나: 탑 조심\n아리: 미드 밀고 갈게요");
        Require(visionCommitted.Count == 1 && visionCommitted[0].NormalizedText.Contains("미드 밀고 갈게요"),
            "Vision commit was swallowed by prior local peek.");

        // Subsequent frame with no new lines stays deduplicated.
        Require(deduplicator.FindNewLineResults("레오나: 탑 조심\n아리: 미드 밀고 갈게요").Count == 0,
            "Committed Vision line was emitted twice.");
        return Task.CompletedTask;
    }

    public static async Task TranslationCompatibilityDowngradeIsCachedAsync()
    {
        var requestCount = 0;
        var seenThinkingCount = 0;
        var handler = new CompatibilityStubHandler((body, uri) =>
        {
            requestCount++;
            if (uri.AbsolutePath.EndsWith("/chat/completions/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Duplicate /chat/completions path was requested.");
            }
            if (body.Contains("\"thinking\"", StringComparison.Ordinal) || body.Contains("\"response_format\"", StringComparison.Ordinal))
            {
                seenThinkingCount++;
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":\"unsupported parameter\"}", Encoding.UTF8, "application/json")
                };
            }
            var responseJson = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new
                    {
                        finish_reason = "stop",
                        message = new
                        {
                            content = JsonSerializer.Serialize(new
                            {
                                displayLines = new[] { new { id = "line-1", translation = "小心上路。" } },
                                toxicityFiltered = false
                            })
                        }
                    }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        using var service = new OpenAiCompatibleTranslationService(
            "https://api.deepseek.com/v1/chat/completions",
            "deepseek-chat",
            "test-key",
            handler);
        var firstRequest = new TranslationRequest(new[] { "탑 조심" }, Array.Empty<HeroMention>(), SpeechFilterLevel.Standard, 64);
        var secondRequest = new TranslationRequest(new[] { "미드 조심" }, Array.Empty<HeroMention>(), SpeechFilterLevel.Standard, 64);
        var first = await service.TranslateAsync(firstRequest, CancellationToken.None);
        var second = await service.TranslateAsync(secondRequest, CancellationToken.None);
        Require(first.DisplayLines[0] == "小心上路。" && second.DisplayLines[0] == "小心上路。",
            "Downgraded requests did not return valid translations.");
        Require(seenThinkingCount == 1 && requestCount == 3,
            $"Expected compatibility downgrade to be cached (seenOptional=1, totalRequests=3), got seenOptional={seenThinkingCount}, totalRequests={requestCount}.");
    }

    public static async Task SettingsStoreSurvivesNullPropertiesAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RiftLens-null-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            await File.WriteAllTextAsync(path, """
                {
                  "SchemaVersion": 11,
                  "SpeechVolume": 42,
                  "CustomThemeColor": null,
                  "InterfacePalette": null,
                  "ApiBaseUrl": null,
                  "ApiModel": null,
                  "OutputDeviceIndex": -99
                }
                """);
            var store = new SettingsStore(path);
            var loaded = await store.LoadAsync();
            Require(store.LoadWarning is null, "Null optional properties triggered a full settings reset.");
            Require(loaded.SpeechVolume == 42, "Valid settings were lost when null properties were present.");
            Require(loaded.CustomThemeColor == "#6f7f91" && loaded.InterfacePalette == "porcelain",
                "Null palette properties did not fall back cleanly.");
            Require(loaded.ApiBaseUrl == "https://api.deepseek.com" && loaded.ApiModel == "deepseek-v4-flash",
                "Null API endpoint properties did not fall back cleanly.");
            Require(loaded.VisionApiModel == DeepSeekVisionOcrService.ModelName,
                "Missing VisionApiModel did not fall back to default.");
            Require(loaded.CustomTtsBaseUrl == string.Empty && loaded.CustomTtsModel == OpenAiCompatibleSpeechClient.DefaultModel,
                "Missing CustomTts properties did not fall back cleanly.");
            Require(loaded.OutputDeviceIndex == -1,
                "Out-of-range output device index was not normalized properly.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static async Task ShortLineTranslationCacheReusesAndRebindsSpeakerAsync()
    {
        var calls = 0;
        using var handler = new CompatibilityStubHandler((body, _) =>
        {
            Interlocked.Increment(ref calls);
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
        });
        using var translator = new OpenAiCompatibleTranslationService(
            "https://api.deepseek.com",
            "deepseek-v4-flash",
            "test-key",
            handler);

        var first = await translator.TranslateAsync(new TranslationRequest(
            new[] { "mid f" },
            Array.Empty<HeroMention>(),
            SpeechFilterLevel.Standard,
            64,
            "阿狸",
            true,
            AppLanguage.Chinese), CancellationToken.None);
        var second = await translator.TranslateAsync(new TranslationRequest(
            new[] { "mid f" },
            Array.Empty<HeroMention>(),
            SpeechFilterLevel.Standard,
            64,
            "蕾欧娜",
            true,
            AppLanguage.Chinese), CancellationToken.None);

        Require(calls == 1, $"Expected recurring short phrase to hit LRU cache (got {calls} network calls).");
        Require(first.DisplayLines[0] == "中路没闪" && second.DisplayLines[0] == "中路没闪",
            "Cached translation text did not match.");
        Require(first.Speaker == "阿狸" && second.Speaker == "蕾欧娜"
            && first.DisplayTranslation == "阿狸：中路没闪"
            && second.DisplayTranslation == "蕾欧娜：中路没闪",
            "Cached translation must re-run LocalSpeechPlanner with the current speaker.");
    }

    public static async Task ConfigurableVisionAdapterSupportsNonDeepSeekModelAsync()
    {
        string? capturedBody = null;
        Uri? capturedUri = null;
        using var handler = new CompatibilityStubHandler((body, uri) =>
        {
            capturedBody = body;
            capturedUri = uri;
            var json = """
                {
                  "choices": [
                    {
                      "message": {
                        "content": "{\"lines\":[\"아리: mid 来一下\"]}"
                      }
                    }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });
        using var vision = new DeepSeekVisionOcrService(
            "http://127.0.0.1:8000/v1/chat/completions",
            "local-key",
            handler,
            model: "PaddleOCR-VL-1.8");
        Require(vision.ActiveModel == "PaddleOCR-VL-1.8", "ActiveModel did not expose configured vision model.");

        using var bitmap = new Bitmap(80, 30);
        var result = await vision.RecognizeAsync(bitmap, CancellationToken.None);
        Require(capturedUri?.ToString() == "http://127.0.0.1:8000/v1/chat/completions",
            $"Unexpected vision endpoint URI: {capturedUri}");
        Require(capturedBody is not null && capturedBody.Contains("\"model\":\"PaddleOCR-VL-1.8\"", StringComparison.Ordinal),
            "Configured vision model was not sent in request payload.");
        Require(!capturedBody!.Contains("\"thinking\"", StringComparison.Ordinal),
            "Non-DeepSeek Vision endpoint should not receive DeepSeek-specific thinking parameter.");
        Require(result.RawText.Contains("아리: mid 来一下", StringComparison.Ordinal),
            "Vision OCR response did not parse expected line.");
    }

    public static async Task OpenAiCompatibleSpeechClientSerializesAndNormalizesAsync()
    {
        string? capturedBody = null;
        Uri? capturedUri = null;
        using var handler = new CompatibilityStubHandler((body, uri) =>
        {
            capturedBody = body;
            capturedUri = uri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 0x49, 0x44, 0x33, 0x04, 0x00 })
            };
        });
        using var client = new OpenAiCompatibleSpeechClient(
            "http://127.0.0.1:8880/v1/audio/speech",
            apiKey: null,
            model: "kokoro-v1",
            voice: "zf_xiaoxiao",
            handler: handler);
        var bytes = await client.SynthesizeAsync("中路交闪", 16, AppLanguage.Chinese, CancellationToken.None);
        Require(capturedUri?.ToString() == "http://127.0.0.1:8880/v1/audio/speech",
            $"Unexpected TTS endpoint URI: {capturedUri}");
        Require(capturedBody is not null
            && capturedBody.Contains("\"model\":\"kokoro-v1\"", StringComparison.Ordinal)
            && capturedBody.Contains("\"voice\":\"zf_xiaoxiao\"", StringComparison.Ordinal)
            && capturedBody.Contains("\"response_format\":\"mp3\"", StringComparison.Ordinal),
            "OpenAI-compatible TTS payload missing expected model/voice/format fields.");
        Require(bytes.Length == 5, "OpenAI-compatible TTS client did not return expected audio bytes.");
    }

    public static async Task CustomGlossaryReloadsAndAppliesUserSlangAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RiftLens-custom-glossary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "custom_glossary.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "terms": [
                    { "aliases": ["테스트은어", "testslang"], "chinese": "自定义术语", "english": "custom term" }
                  ]
                }
                """);
            var loadedCount = GameTermGlossary.ReloadCustomGlossary(path);
            Require(loadedCount == 1 && GameTermGlossary.CustomTermCount == 1,
                $"Expected 1 custom glossary term, got {loadedCount}.");
            var replacedZh = GameTermGlossary.ReplaceTerms("테스트은어 체크", AppLanguage.Chinese);
            var replacedEn = GameTermGlossary.ReplaceTerms("testslang check", AppLanguage.English);
            Require(replacedZh.Contains("自定义术语", StringComparison.Ordinal),
                $"Custom Chinese glossary term was not applied: {replacedZh}");
            Require(replacedEn.Contains("custom term", StringComparison.Ordinal),
                $"Custom English glossary term was not applied: {replacedEn}");
        }
        finally
        {
            GameTermGlossary.ReloadCustomGlossary(Path.Combine(directory, "nonexistent.json"));
            Directory.Delete(directory, recursive: true);
        }
    }

    public static Task GlobalHotkeyMessageMatchingAsync()
    {
        Require(GlobalHotkeyManager.TryMatchMessage(
            GlobalHotkeyManager.WmHotkey,
            (IntPtr)GlobalHotkeyManager.HotkeyTogglePauseId) == GlobalHotkeyAction.TogglePause,
            "Pause hotkey message did not match.");
        Require(GlobalHotkeyManager.TryMatchMessage(
            GlobalHotkeyManager.WmHotkey,
            (IntPtr)GlobalHotkeyManager.HotkeyToggleMuteId) == GlobalHotkeyAction.ToggleMute,
            "Mute hotkey message did not match.");
        Require(GlobalHotkeyManager.TryMatchMessage(0x0001, (IntPtr)GlobalHotkeyManager.HotkeyTogglePauseId) is null,
            "Non-WM_HOTKEY message matched unexpectedly.");
        using var manager = new GlobalHotkeyManager();
        manager.UpdateRegistration(IntPtr.Zero, true);
        Require(!manager.IsPauseHotkeyActive && !manager.IsMuteHotkeyActive,
            "Zero handle should not register active hotkeys.");
        return Task.CompletedTask;
    }

    public static async Task ChallengeSetOcrAndClassificationGateAsync()
    {
        var summary = await AccuracyEvaluationBenchmark.RunAsync();
        Require(summary.MeanCer <= 0.12,
            $"Challenge-set OCR CER regressed above threshold: {summary.MeanCer:P2}");
        Require(summary.ClassificationAccuracy >= 0.85,
            $"Challenge-set classification accuracy too low: {summary.ClassificationAccuracy:P1}");
        Require(summary.HudLeakRate == 0,
            $"HUD/system lines leaked into PlayerChat: {summary.HudLeakRate:P1}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class CompatibilityStubHandler(Func<string, Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(token);
            return respond(body, request.RequestUri!);
        }
    }
}
