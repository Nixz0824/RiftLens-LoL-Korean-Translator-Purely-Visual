using System.Diagnostics;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Text.Json;
using RiftLens.Models;
using RiftLens.Services;

internal static class AccuracyEvaluationBenchmark
{
    public static async Task<AccuracySummary> RunAsync(string? outputPath = null)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        using var ocr = new BundledOcrService(Path.Combine(root, ".tools", "ocr-benchmark-models"));
        ocr.WarmUp();
        var classifier = new ChatMessageClassifier();

        var cases = new[]
        {
            new ChallengeFrame(
                "textured-player-chat-kr",
                new[]
                {
                    new ChallengeLine("[팀] PlayerOne (레오나): 탑 합류 좀, 상대 정글 조심해", GameMessageKind.PlayerChat, LineTone.PlayerCyan),
                    new ChallengeLine("[팀] PlayerTwo (아리): 미드 밀고 바텀 로밍 갈게요", GameMessageKind.PlayerChat, LineTone.PlayerCyan),
                    new ChallengeLine("[팀] PlayerThree (징크스): 용 앞 시야 먼저 잡아 주세요", GameMessageKind.PlayerChat, LineTone.PlayerCyan)
                },
                BackgroundSeed: 11),
            new ChallengeFrame(
                "mixed-trilingual-callout",
                new[]
                {
                    new ChallengeLine("[팀] AhriMain (아리): mid 来一下", GameMessageKind.PlayerChat, LineTone.PlayerCyan),
                    new ChallengeLine("[팀] TopCarry (레오나): 탑 조심, dragon 先看视野", GameMessageKind.PlayerChat, LineTone.PlayerCyan),
                    new ChallengeLine("[팀] AdcKR (징크스): 1213mid", GameMessageKind.PlayerChat, LineTone.PlayerCyan)
                },
                BackgroundSeed: 23),
            new ChallengeFrame(
                "hud-and-system-separation",
                new[]
                {
                    new ChallengeLine("레오나 님이 적의 실종 신호를 보냈습니다.", GameMessageKind.TacticalSignal, LineTone.SignalYellow),
                    new ChallengeLine("적이 포탑을 파괴했습니다!", GameMessageKind.ObjectiveEvent, LineTone.WarningRed),
                    new ChallengeLine("아리 (아리) 님이 쓰레쉬 (쓰레쉬) 님을 처치했습니다!", GameMessageKind.KillEvent, LineTone.WarningRed),
                    new ChallengeLine("[팀] SupportKR (쓰레쉬): 점멸 빠졌어요 후퇴하세요", GameMessageKind.PlayerChat, LineTone.PlayerCyan)
                },
                BackgroundSeed: 37)
        };

        var perFrame = new List<object>();
        var allCer = new List<double>();
        var latencies = new List<double>();
        var totalClassified = 0;
        var correctClassified = 0;
        var nonPlayerCount = 0;
        var hudLeakedToPlayerChat = 0;

        foreach (var frame in cases)
        {
            using var bitmap = RenderTexturedGameChat(frame);
            var timer = Stopwatch.StartNew();
            var doc = await ocr.RecognizeDetailedAsync(bitmap, CancellationToken.None, ocrScale: 3);
            timer.Stop();
            latencies.Add(timer.Elapsed.TotalMilliseconds);

            var expectedText = NormalizeForCer(string.Join(" ", frame.Lines.Select(l => l.Text)));
            var actualText = NormalizeForCer(doc.RawText);
            var cer = ComputeCer(expectedText, actualText);
            allCer.Add(cer);

            var recognizedLines = doc.Lines.Count > 0
                ? doc.Lines.ToArray()
                : doc.RawText
                    .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(t => new OcrRecognizedLine(t, Rectangle.Empty, 0.7f))
                    .ToArray();

            var matchedLines = Math.Min(frame.Lines.Length, recognizedLines.Length);
            for (var i = 0; i < matchedLines; i++)
            {
                var expectedKind = frame.Lines[i].ExpectedKind;
                var classified = classifier.Classify(recognizedLines[i].Text, recognizedLines[i].ColorEvidence);
                totalClassified++;
                if (classified.Kind == expectedKind)
                {
                    correctClassified++;
                }
                if (expectedKind != GameMessageKind.PlayerChat)
                {
                    nonPlayerCount++;
                    if (classified.Kind == GameMessageKind.PlayerChat)
                    {
                        hudLeakedToPlayerChat++;
                    }
                }
            }

            perFrame.Add(new
            {
                frame.Name,
                elapsedMs = Math.Round(timer.Elapsed.TotalMilliseconds, 2),
                cer = Math.Round(cer, 4),
                expectedLineCount = frame.Lines.Length,
                recognizedLineCount = recognizedLines.Length,
                recognizedLines = recognizedLines.Select(l => l.Text).ToArray()
            });
        }

        var meanCer = allCer.Average();
        var classificationAccuracy = totalClassified == 0 ? 0 : correctClassified / (double)totalClassified;
        var hudLeakRate = nonPlayerCount == 0 ? 0 : hudLeakedToPlayerChat / (double)nonPlayerCount;
        var sortedLat = latencies.Order().ToArray();
        var summary = new AccuracySummary(
            cases.Length,
            Math.Round(meanCer, 4),
            Math.Round(classificationAccuracy, 4),
            Math.Round(hudLeakRate, 4),
            Math.Round(sortedLat[(sortedLat.Length - 1) / 2], 2),
            Math.Round(sortedLat[^1], 2));

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var fullOutput = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullOutput)!);
            await File.WriteAllTextAsync(fullOutput, JsonSerializer.Serialize(new
            {
                measuredAt = DateTimeOffset.Now,
                runtime = Environment.Version.ToString(),
                summary,
                frames = perFrame
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("ACCURACY_EVAL " + JsonSerializer.Serialize(summary));
        }

        return summary;
    }

    private static Bitmap RenderTexturedGameChat(ChallengeFrame frame)
    {
        const int width = 920;
        var height = 28 + frame.Lines.Length * 36;
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        // Simulate a dark translucent League chat backdrop over subtle Summoner's Rift terrain tones.
        var rng = new Random(frame.BackgroundSeed);
        g.Clear(Color.FromArgb(24, 34, 42));
        for (var i = 0; i < 18; i++)
        {
            var x = rng.Next(0, width - 40);
            var y = rng.Next(0, height - 12);
            var w = rng.Next(40, 140);
            var h = rng.Next(12, 34);
            using var patch = new SolidBrush(Color.FromArgb(
                20 + rng.Next(0, 18),
                30 + rng.Next(0, 22),
                36 + rng.Next(0, 24)));
            g.FillRectangle(patch, x, y, w, h);
        }

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Malgun Gothic", 17, FontStyle.Regular, GraphicsUnit.Pixel);
        using var cyanBrush = new SolidBrush(Color.FromArgb(88, 206, 232));
        using var yellowBrush = new SolidBrush(Color.FromArgb(236, 204, 96));
        using var redBrush = new SolidBrush(Color.FromArgb(235, 110, 102));

        for (var i = 0; i < frame.Lines.Length; i++)
        {
            var line = frame.Lines[i];
            var y = 14 + i * 34;
            if (line.Tone == LineTone.PlayerCyan)
            {
                var colonIdx = line.Text.IndexOf(':');
                if (colonIdx > 0)
                {
                    var prefix = line.Text[..(colonIdx + 1)] + " ";
                    var body = line.Text[(colonIdx + 1)..].TrimStart();
                    g.DrawString(prefix, font, Brushes.Black, 17, y + 1);
                    g.DrawString(prefix, font, cyanBrush, 16, y);
                    var prefixWidth = g.MeasureString(prefix, font).Width;
                    g.DrawString(body, font, Brushes.Black, 16 + prefixWidth - 4 + 1, y + 1);
                    g.DrawString(body, font, Brushes.WhiteSmoke, 16 + prefixWidth - 4, y);
                    continue;
                }
            }

            var brush = line.Tone switch
            {
                LineTone.SignalYellow => yellowBrush,
                LineTone.WarningRed => redBrush,
                _ => Brushes.WhiteSmoke
            };
            g.DrawString(line.Text, font, Brushes.Black, 17, y + 1);
            g.DrawString(line.Text, font, brush, 16, y);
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

    private enum LineTone
    {
        PlayerCyan,
        SignalYellow,
        WarningRed
    }

    private sealed record ChallengeLine(string Text, GameMessageKind ExpectedKind, LineTone Tone);
    private sealed record ChallengeFrame(string Name, ChallengeLine[] Lines, int BackgroundSeed);
}

internal sealed record AccuracySummary(
    int Frames,
    double MeanCer,
    double ClassificationAccuracy,
    double HudLeakRate,
    double P50LatencyMs,
    double MaxLatencyMs);
