using System.Buffers;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using RiftLens.Models;

namespace RiftLens.Services;

internal sealed class PaddleOcrEngine : IDisposable
{
    private const float DetectionPixelThreshold = 0.30f;
    private const float DetectionBoxThreshold = 0.60f;
    private const int DetectionLongSidePerScaleStep = 320;
    private const int RecognitionHeight = 48;
    private const int RecognitionMaxWidth = 1600;
    private const int MaxLineCacheEntries = 64;

    private static readonly float[] DetLutB = BuildDetLut(0.485f, 0.229f);
    private static readonly float[] DetLutG = BuildDetLut(0.456f, 0.224f);
    private static readonly float[] DetLutR = BuildDetLut(0.406f, 0.225f);
    private static readonly float[] RecLut = BuildRecLut();

    private readonly InferenceSession _detector;
    private readonly InferenceSession _koreanRecognizer;
    private readonly InferenceSession _chineseRecognizer;
    private readonly string _detectorInput;
    private readonly string _koreanInput;
    private readonly string _chineseInput;
    private readonly string[] _koreanDictionary;
    private readonly string[] _chineseDictionary;

    // Calls are serialized by BundledOcrService. Retain bounded scratch buffers
    // across frames instead of allocating large arrays on every inference.
    private float[] _detectionValues = Array.Empty<float>();
    private float[] _recognitionValues = Array.Empty<float>();
    private byte[] _detectionMask = Array.Empty<byte>();
    private int[] _componentQueue = Array.Empty<int>();
    private byte[] _frameBgr = Array.Empty<byte>();
    private byte[] _rawRowScratch = Array.Empty<byte>();
    private readonly byte[] _recScratchBgr;
    private readonly Dictionary<LineCropKey, CachedLineResult> _lineCache = new();
    private readonly Queue<LineCropKey> _lineCacheOrder = new();
    private bool _disposed;

    public PaddleOcrEngine(string modelDirectory)
    {
        using var options = CreateSessionOptions();
        _detector = new InferenceSession(
            Path.Combine(modelDirectory, "ppocrv5_mobile_det.onnx"),
            options);
        _koreanRecognizer = new InferenceSession(
            Path.Combine(modelDirectory, "ppocrv5_mobile_rec_korean.onnx"),
            options);
        _chineseRecognizer = new InferenceSession(
            Path.Combine(modelDirectory, "ppocrv5_mobile_rec_chinese.onnx"),
            options);
        _detectorInput = _detector.InputMetadata.Keys.Single();
        _koreanInput = _koreanRecognizer.InputMetadata.Keys.Single();
        _chineseInput = _chineseRecognizer.InputMetadata.Keys.Single();
        _koreanDictionary = File.ReadAllLines(
            Path.Combine(modelDirectory, "ppocrv5_korean_dict.txt"));
        _chineseDictionary = File.ReadAllLines(
            Path.Combine(modelDirectory, "ppocrv5_dict.txt"));
        _recScratchBgr = new byte[RecognitionMaxWidth * 3 * RecognitionHeight];
    }

    public string Recognize(
        Bitmap bitmap,
        int ocrScale,
        CancellationToken cancellationToken) =>
        RecognizeDetailed(bitmap, ocrScale, cancellationToken).RawText;

    public OcrDocument RecognizeDetailed(
        Bitmap bitmap,
        int ocrScale,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var srcWidth = bitmap.Width;
        var srcHeight = bitmap.Height;
        if (srcWidth <= 0 || srcHeight <= 0)
        {
            return OcrDocument.FromText(string.Empty);
        }

        var (frameBgr, frameStride) = ReadFrameBgr(bitmap);
        var lines = DetectLines(bitmap, srcWidth, srcHeight, ocrScale, cancellationToken);
        if (lines.Count == 0 && srcWidth >= srcHeight * 3)
        {
            lines.Add(new Rectangle(0, 0, srcWidth, srcHeight));
        }
        if (lines.Count > 1 && TouchesTopEdge(lines[0], srcHeight))
        {
            lines.RemoveAt(0);
        }

        var recognized = new List<OcrRecognizedLine>(lines.Count);
        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cropKey = ComputeCropKey(frameBgr, frameStride, line);
            if (_lineCache.TryGetValue(cropKey, out var cached))
            {
                if (!string.IsNullOrWhiteSpace(cached.Text))
                {
                    recognized.Add(new OcrRecognizedLine(
                        cached.Text,
                        line,
                        cached.Confidence,
                        cached.ColorEvidence));
                }
                continue;
            }

            var candidate = RecognizeLine(bitmap, frameBgr, frameStride, line, cancellationToken);
            var colorEvidence = string.IsNullOrWhiteSpace(candidate.Text)
                ? null
                : OcrColorAnalyzer.AnalyzeBgr(frameBgr, frameStride, line, candidate.Text);
            CacheLineResult(cropKey, new CachedLineResult(candidate.Text, candidate.Confidence, colorEvidence));
            if (!string.IsNullOrWhiteSpace(candidate.Text))
            {
                recognized.Add(new OcrRecognizedLine(
                    candidate.Text,
                    line,
                    candidate.Confidence,
                    colorEvidence));
            }
        }
        return new OcrDocument(
            string.Join(Environment.NewLine, recognized.Select(line => line.Text)),
            recognized);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _detector.Dispose();
        _koreanRecognizer.Dispose();
        _chineseRecognizer.Dispose();
    }

    private OcrTextCandidate RecognizeLine(
        Bitmap sourceBitmap,
        byte[] frameBgr,
        int frameStride,
        Rectangle line,
        CancellationToken cancellationToken)
    {
        var spans = SegmentWords(frameBgr, frameStride, line);
        if (spans.Count >= 2 && spans.Count <= 18)
        {
            var selected = new List<OcrTextCandidate>(spans.Count);
            for (var i = 0; i < spans.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var span = spans[i];
                var rect = new Rectangle(line.X + span.Start, line.Y, span.End - span.Start, line.Height);
                var candidate = RecognizeSingleWithBothModels(sourceBitmap, rect, cancellationToken);
                if (candidate.Text.Length > 0 && candidate.Confidence >= 0.24f)
                {
                    selected.Add(candidate);
                }
            }

            var segmented = TrilingualOcrFusion.JoinSegments(selected);
            if (selected.Count >= 2 && HasReadableText(segmented))
            {
                var strongest = selected[0];
                var sumConf = 0f;
                for (var i = 0; i < selected.Count; i++)
                {
                    sumConf += selected[i].Confidence;
                    if (selected[i].Confidence > strongest.Confidence)
                    {
                        strongest = selected[i];
                    }
                }
                return new OcrTextCandidate(
                    segmented,
                    sumConf / selected.Count,
                    strongest.Model);
            }
        }

        return RecognizeSingleWithBothModels(sourceBitmap, line, cancellationToken);
    }

    private OcrTextCandidate RecognizeSingleWithBothModels(
        Bitmap sourceBitmap,
        Rectangle region,
        CancellationToken cancellationToken)
    {
        var width = ComputeRecognitionWidth(region.Width, region.Height);
        var totalElements = 3 * RecognitionHeight * width;
        if (_recognitionValues.Length < totalElements)
        {
            _recognitionValues = new float[totalElements];
        }

        FillRecognitionTensor(sourceBitmap, region, _recognitionValues, 0, width, width);
        var tensor = new DenseTensor<float>(
            _recognitionValues.AsMemory(0, totalElements),
            new[] { 1, 3, RecognitionHeight, width });

        cancellationToken.ThrowIfCancellationRequested();
        var korean = RecognizeSingle(
            _koreanRecognizer,
            _koreanInput,
            _koreanDictionary,
            OcrRecognitionModel.KoreanEnglish,
            tensor);
        if (CanSkipChineseRecognizer(korean))
        {
            return korean;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var chinese = RecognizeSingle(
            _chineseRecognizer,
            _chineseInput,
            _chineseDictionary,
            OcrRecognitionModel.ChineseEnglish,
            tensor);
        return TrilingualOcrFusion.Select(korean, chinese);
    }

    private static int ComputeRecognitionWidth(int width, int height)
    {
        var ratio = width / (double)Math.Max(1, height);
        return Math.Clamp(
            RoundUp((int)Math.Ceiling(ratio * RecognitionHeight), 4),
            32,
            RecognitionMaxWidth);
    }

    private static bool CanSkipChineseRecognizer(OcrTextCandidate korean)
    {
        if (korean.Confidence < 0.94f || string.IsNullOrWhiteSpace(korean.Text))
        {
            return false;
        }

        var hasHangul = false;
        var hasDigitOrAscii = false;
        var length = 0;
        foreach (var ch in korean.Text)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            length++;
            if (ch is >= '\uAC00' and <= '\uD7A3')
            {
                hasHangul = true;
            }
            else if (ch is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                hasDigitOrAscii = true;
            }
            else if (ch is ':' or '：' or '[' or ']' or '(' or ')' or '.' or ',' or '-' or '!' or '?' or '/' or '_')
            {
                continue;
            }
            else
            {
                return false;
            }
        }

        if (length < 2)
        {
            return false;
        }

        // Pure Hangul or high-confidence Hangul+ASCII tokens are native to the Korean recognizer.
        // Pure numeric/timestamp tokens also never benefit from running the Chinese model.
        return hasHangul || (hasDigitOrAscii && korean.Confidence >= 0.96f);
    }

    private static OcrTextCandidate RecognizeSingle(
        InferenceSession session,
        string inputName,
        string[] dictionary,
        OcrRecognitionModel model,
        DenseTensor<float> tensor)
    {
        using var results = session.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor(inputName, tensor)
        });
        var output = results.First().AsTensor<float>();
        var dimensions = output.Dimensions;
        if (dimensions.Length != 3 || dimensions[0] < 1)
        {
            return new OcrTextCandidate(string.Empty, 0f, model);
        }

        var timeSteps = dimensions[1];
        var classes = dimensions[2];
        ReadOnlySpan<float> values = output is DenseTensor<float> dense
            ? dense.Buffer.Span : output.ToArray();
        return DecodeCtc(values, 0, timeSteps, classes, dictionary, model);
    }

    private static OcrTextCandidate DecodeCtc(
        ReadOnlySpan<float> values,
        int batchOffset,
        int timeSteps,
        int classes,
        string[] dictionary,
        OcrRecognitionModel model)
    {
        var text = new StringBuilder(Math.Min(timeSteps, 64));
        var confidence = 0f;
        var accepted = 0;
        var previous = -1;
        for (var time = 0; time < timeSteps; time++)
        {
            var offset = batchOffset + time * classes;
            var bestIndex = 0;
            var bestScore = values[offset];
            for (var index = 1; index < classes; index++)
            {
                var score = values[offset + index];
                if (score > bestScore)
                {
                    bestIndex = index;
                    bestScore = score;
                }
            }

            if (bestIndex != 0 && bestIndex != previous && bestIndex - 1 < dictionary.Length)
            {
                text.Append(dictionary[bestIndex - 1]);
                confidence += bestScore;
                accepted++;
            }
            previous = bestIndex;
        }

        return new OcrTextCandidate(
            text.ToString().Normalize(NormalizationForm.FormC),
            accepted == 0 ? 0f : confidence / accepted,
            model);
    }

    private List<Rectangle> DetectLines(
        Bitmap source,
        int srcWidth,
        int srcHeight,
        int ocrScale,
        CancellationToken cancellationToken)
    {
        var detectionLongSide = DetectionLongSidePerScaleStep * Math.Clamp(ocrScale, 3, 4);
        var scale = detectionLongSide / (double)Math.Max(srcWidth, srcHeight);
        var inputWidth = Math.Max(32, RoundToNearest(srcWidth * scale, 32));
        var inputHeight = Math.Max(32, RoundToNearest(srcHeight * scale, 32));
        var tensor = CreateDetectionTensor(source, inputWidth, inputHeight);
        cancellationToken.ThrowIfCancellationRequested();
        using var results = _detector.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor(_detectorInput, tensor)
        });
        var output = results.First().AsTensor<float>();
        var dimensions = output.Dimensions;
        if (dimensions.Length != 4 || dimensions[0] < 1 || dimensions[1] < 1)
        {
            return new List<Rectangle>();
        }

        var outputHeight = dimensions[2];
        var outputWidth = dimensions[3];
        ReadOnlySpan<float> probabilities = output is DenseTensor<float> dense
            ? dense.Buffer.Span : output.ToArray();
        var components = FindComponents(probabilities, outputWidth, outputHeight);
        var ratioX = srcWidth / (double)outputWidth;
        var ratioY = srcHeight / (double)outputHeight;
        var boxes = new List<Rectangle>(components.Count);
        foreach (var component in components)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var componentHeight = component.Bottom - component.Top + 1;
            var expandX = Math.Max(3, (int)Math.Round(componentHeight * 0.55));
            var expandY = Math.Max(2, (int)Math.Round(componentHeight * 0.35));
            var left = Math.Clamp(
                (int)Math.Floor((component.Left - expandX) * ratioX),
                0,
                srcWidth - 1);
            var top = Math.Clamp(
                (int)Math.Floor((component.Top - expandY) * ratioY),
                0,
                srcHeight - 1);
            var right = Math.Clamp(
                (int)Math.Ceiling((component.Right + 1 + expandX) * ratioX),
                left + 1,
                srcWidth);
            var bottom = Math.Clamp(
                (int)Math.Ceiling((component.Bottom + 1 + expandY) * ratioY),
                top + 1,
                srcHeight);
            var box = Rectangle.FromLTRB(left, top, right, bottom);
            if (box.Width >= 4 && box.Height >= 4)
            {
                boxes.Add(box);
            }
        }
        return MergeLineBoxes(boxes);
    }

    private List<DetectionComponent> FindComponents(
        ReadOnlySpan<float> probabilities,
        int width,
        int height)
    {
        var pixelCount = width * height;
        if (_detectionMask.Length < pixelCount) _detectionMask = new byte[pixelCount];
        if (_componentQueue.Length < pixelCount) _componentQueue = new int[pixelCount];
        var mask = _detectionMask;
        for (var index = 0; index < pixelCount; index++)
        {
            mask[index] = probabilities[index] >= DetectionPixelThreshold ? (byte)1 : (byte)0;
        }

        var queue = _componentQueue;
        var result = new List<DetectionComponent>();
        for (var start = 0; start < pixelCount; start++)
        {
            if (mask[start] == 0)
            {
                continue;
            }

            var head = 0;
            var tail = 0;
            queue[tail++] = start;
            mask[start] = 0;
            var left = start % width;
            var right = left;
            var top = start / width;
            var bottom = top;
            var score = 0f;
            var count = 0;

            while (head < tail)
            {
                var index = queue[head++];
                var x = index % width;
                var y = index / width;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                if (y > bottom) bottom = y;
                score += probabilities[index];
                count++;

                if (x > 0 && mask[index - 1] != 0)
                {
                    mask[index - 1] = 0;
                    queue[tail++] = index - 1;
                }
                if (x + 1 < width && mask[index + 1] != 0)
                {
                    mask[index + 1] = 0;
                    queue[tail++] = index + 1;
                }
                if (y > 0 && mask[index - width] != 0)
                {
                    mask[index - width] = 0;
                    queue[tail++] = index - width;
                }
                if (y + 1 < height && mask[index + width] != 0)
                {
                    mask[index + width] = 0;
                    queue[tail++] = index + width;
                }
            }

            if (right - left + 1 >= 4
                && bottom - top + 1 >= 3
                && count >= 12
                && score / count >= DetectionBoxThreshold)
            {
                result.Add(new DetectionComponent(left, top, right, bottom));
            }
        }
        return result;
    }

    private static List<Rectangle> MergeLineBoxes(List<Rectangle> boxes)
    {
        boxes.Sort(static (a, b) =>
        {
            var topCompare = a.Top.CompareTo(b.Top);
            return topCompare != 0 ? topCompare : a.Left.CompareTo(b.Left);
        });
        var merged = new List<Rectangle>(boxes.Count);
        for (var i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var mergedIndex = -1;
            for (var index = 0; index < merged.Count; index++)
            {
                var candidate = merged[index];
                var overlap = Math.Min(candidate.Bottom, box.Bottom)
                    - Math.Max(candidate.Top, box.Top);
                var minimumHeight = Math.Min(candidate.Height, box.Height);
                var centerDistance = Math.Abs(
                    (candidate.Top + candidate.Bottom) / 2.0
                    - (box.Top + box.Bottom) / 2.0);
                var horizontalGap = Math.Max(
                    0,
                    Math.Max(candidate.Left, box.Left) - Math.Min(candidate.Right, box.Right));
                if ((overlap >= minimumHeight * 0.42 || centerDistance <= minimumHeight * 0.45)
                    && horizontalGap <= Math.Max(candidate.Height, box.Height) * 8)
                {
                    mergedIndex = index;
                    break;
                }
            }

            if (mergedIndex < 0)
            {
                merged.Add(box);
            }
            else
            {
                merged[mergedIndex] = Rectangle.Union(merged[mergedIndex], box);
            }
        }
        merged.Sort(static (a, b) =>
        {
            var topCompare = a.Top.CompareTo(b.Top);
            return topCompare != 0 ? topCompare : a.Left.CompareTo(b.Left);
        });
        return merged;
    }

    private static List<(int Start, int End)> SegmentWords(
        byte[] frameBgr,
        int frameStride,
        Rectangle line)
    {
        var width = line.Width;
        var height = line.Height;
        Span<int> histB = stackalloc int[256];
        Span<int> histG = stackalloc int[256];
        Span<int> histR = stackalloc int[256];
        histB.Clear();
        histG.Clear();
        histR.Clear();

        var sampleCount = 0;
        var topRowOffset = line.Y * frameStride + line.X * 3;
        var bottomRowOffset = (line.Y + height - 1) * frameStride + line.X * 3;
        for (var x = 0; x < width; x++)
        {
            var offT = topRowOffset + x * 3;
            histB[frameBgr[offT]]++;
            histG[frameBgr[offT + 1]]++;
            histR[frameBgr[offT + 2]]++;

            var offB = bottomRowOffset + x * 3;
            histB[frameBgr[offB]]++;
            histG[frameBgr[offB + 1]]++;
            histR[frameBgr[offB + 2]]++;
            sampleCount += 2;
        }
        var rightColDelta = (width - 1) * 3;
        for (var y = 0; y < height; y++)
        {
            var offL = (line.Y + y) * frameStride + line.X * 3;
            histB[frameBgr[offL]]++;
            histG[frameBgr[offL + 1]]++;
            histR[frameBgr[offL + 2]]++;

            var offR = offL + rightColDelta;
            histB[frameBgr[offR]]++;
            histG[frameBgr[offR + 1]]++;
            histR[frameBgr[offR + 2]]++;
            sampleCount += 2;
        }

        var middle = sampleCount / 2;
        var bgB = MedianFromHistogram(histB, middle);
        var bgG = MedianFromHistogram(histG, middle);
        var bgR = MedianFromHistogram(histR, middle);

        var occupiedRent = width > 1024 ? ArrayPool<bool>.Shared.Rent(width) : null;
        Span<bool> occupied = occupiedRent is not null
            ? occupiedRent.AsSpan(0, width)
            : stackalloc bool[width];
        occupied.Clear();

        try
        {
            // Keep thin horizontal Hangul strokes (e.g. ㄴ + ㅏ in 나) connected across columns.
            var minimumPixels = Math.Max(1, (int)Math.Floor(height * 0.06));
            for (var x = 0; x < width; x++)
            {
                var count = 0;
                var colBase = line.Y * frameStride + (line.X + x) * 3;
                for (var y = 0; y < height; y++)
                {
                    var offset = colBase + y * frameStride;
                    var diffB = frameBgr[offset] - bgB;
                    if (diffB < 0) diffB = -diffB;
                    if (diffB >= 20)
                    {
                        if (++count >= minimumPixels)
                        {
                            occupied[x] = true;
                            break;
                        }
                        continue;
                    }
                    var diffG = frameBgr[offset + 1] - bgG;
                    if (diffG < 0) diffG = -diffG;
                    if (diffG >= 20)
                    {
                        if (++count >= minimumPixels)
                        {
                            occupied[x] = true;
                            break;
                        }
                        continue;
                    }
                    var diffR = frameBgr[offset + 2] - bgR;
                    if (diffR < 0) diffR = -diffR;
                    if (diffR >= 20 && ++count >= minimumPixels)
                    {
                        occupied[x] = true;
                        break;
                    }
                }
            }

            var grouped = new List<(int Start, int End)>(12);
            var wordGap = Math.Max(3, (int)Math.Round(height * 0.40));
            var runStart = -1;
            for (var x = 0; x <= width; x++)
            {
                var isOcc = x < width && occupied[x];
                if (isOcc && runStart < 0)
                {
                    runStart = x;
                }
                else if (!isOcc && runStart >= 0)
                {
                    if (grouped.Count > 0 && runStart - grouped[^1].End <= wordGap)
                    {
                        grouped[^1] = (grouped[^1].Start, x);
                    }
                    else
                    {
                        grouped.Add((runStart, x));
                    }
                    runStart = -1;
                }
            }

            var spans = new List<(int Start, int End)>(grouped.Count);
            for (var i = 0; i < grouped.Count; i++)
            {
                var run = grouped[i];
                if (run.End - run.Start >= 2)
                {
                    var s = Math.Max(0, run.Start - 2);
                    var e = Math.Min(width, run.End + 2);
                    if (e > s)
                    {
                        spans.Add((s, e));
                    }
                }
            }
            return spans;
        }
        finally
        {
            if (occupiedRent is not null)
            {
                ArrayPool<bool>.Shared.Return(occupiedRent);
            }
        }
    }

    private DenseTensor<float> CreateDetectionTensor(
        Bitmap source,
        int dstWidth,
        int dstHeight)
    {
        var plane = dstWidth * dstHeight;
        if (_detectionValues.Length < plane * 3) _detectionValues = new float[plane * 3];
        var values = _detectionValues;
        var lutB = DetLutB;
        var lutG = DetLutG;
        var lutR = DetLutR;

        using var resized = new Bitmap(dstWidth, dstHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, dstWidth, dstHeight),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel);
        }

        var data = resized.LockBits(
            new Rectangle(0, 0, dstWidth, dstHeight),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            var stride = Math.Abs(data.Stride);
            var rowBytes = dstWidth * 3;
            if (_rawRowScratch.Length < rowBytes) _rawRowScratch = new byte[rowBytes];
            var row = _rawRowScratch;
            var scan0 = data.Scan0;
            for (var y = 0; y < dstHeight; y++)
            {
                Marshal.Copy(IntPtr.Add(scan0, y * stride), row, 0, rowBytes);
                var dstRow = y * dstWidth;
                for (var x = 0; x < dstWidth; x++)
                {
                    var off = x * 3;
                    var idx = dstRow + x;
                    values[idx] = lutB[row[off]];
                    values[plane + idx] = lutG[row[off + 1]];
                    values[plane * 2 + idx] = lutR[row[off + 2]];
                }
            }
        }
        finally
        {
            resized.UnlockBits(data);
        }

        return new DenseTensor<float>(values.AsMemory(0, plane * 3), new[] { 1, 3, dstHeight, dstWidth });
    }

    private void FillRecognitionTensor(
        Bitmap sourceBitmap,
        Rectangle region,
        float[] values,
        int baseOffset,
        int targetWidth,
        int batchWidth)
    {
        using var segment = sourceBitmap.Clone(region, PixelFormat.Format24bppRgb);
        using var resized = new Bitmap(targetWidth, RecognitionHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(
                segment,
                new Rectangle(0, 0, targetWidth, RecognitionHeight),
                0,
                0,
                segment.Width,
                segment.Height,
                GraphicsUnit.Pixel);
        }

        var data = resized.LockBits(
            new Rectangle(0, 0, targetWidth, RecognitionHeight),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            var stride = Math.Abs(data.Stride);
            var rowBytes = targetWidth * 3;
            var plane = RecognitionHeight * batchWidth;
            var plane1 = baseOffset + plane;
            var plane2 = baseOffset + plane * 2;
            var lut = RecLut;
            var bgr = _recScratchBgr;
            var scan0 = data.Scan0;

            for (var y = 0; y < RecognitionHeight; y++)
            {
                Marshal.Copy(IntPtr.Add(scan0, y * stride), bgr, 0, rowBytes);
                var dstRow = y * batchWidth;
                var lastB = 0f;
                var lastG = 0f;
                var lastR = 0f;
                for (var x = 0; x < targetWidth; x++)
                {
                    var off = x * 3;
                    lastB = lut[bgr[off]];
                    lastG = lut[bgr[off + 1]];
                    lastR = lut[bgr[off + 2]];
                    var idx = dstRow + x;
                    values[baseOffset + idx] = lastB;
                    values[plane1 + idx] = lastG;
                    values[plane2 + idx] = lastR;
                }
                for (var x = targetWidth; x < batchWidth; x++)
                {
                    var idx = dstRow + x;
                    values[baseOffset + idx] = lastB;
                    values[plane1 + idx] = lastG;
                    values[plane2 + idx] = lastR;
                }
            }
        }
        finally
        {
            resized.UnlockBits(data);
        }
    }

    private (byte[] Pixels, int Stride) ReadFrameBgr(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var format = bitmap.PixelFormat;
        var bytesPerPixel = format switch
        {
            PixelFormat.Format24bppRgb => 3,
            PixelFormat.Format32bppRgb or PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb => 4,
            _ => 0
        };

        using var converted = bytesPerPixel == 0
            ? bitmap.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format24bppRgb)
            : null;
        var target = converted ?? bitmap;
        if (bytesPerPixel == 0)
        {
            format = PixelFormat.Format24bppRgb;
            bytesPerPixel = 3;
        }

        var data = target.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly,
            format);
        try
        {
            var dstStride = width * 3;
            var required = dstStride * height;
            if (_frameBgr.Length < required)
            {
                _frameBgr = new byte[required];
            }

            var srcStride = data.Stride;
            var scan0 = data.Scan0;
            if (bytesPerPixel == 3 && srcStride == dstStride)
            {
                Marshal.Copy(scan0, _frameBgr, 0, required);
                return (_frameBgr, dstStride);
            }

            var srcRowBytes = width * bytesPerPixel;
            if (_rawRowScratch.Length < srcRowBytes)
            {
                _rawRowScratch = new byte[srcRowBytes];
            }

            if (bytesPerPixel == 3)
            {
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(scan0, y * srcStride), _frameBgr, y * dstStride, dstStride);
                }
            }
            else
            {
                var rawRow = _rawRowScratch;
                var dst = _frameBgr;
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(scan0, y * srcStride), rawRow, 0, srcRowBytes);
                    var dstOffset = y * dstStride;
                    for (var x = 0; x < width; x++)
                    {
                        var srcOffset = x * 4;
                        dst[dstOffset++] = rawRow[srcOffset];
                        dst[dstOffset++] = rawRow[srcOffset + 1];
                        dst[dstOffset++] = rawRow[srcOffset + 2];
                    }
                }
            }

            return (_frameBgr, dstStride);
        }
        finally
        {
            target.UnlockBits(data);
        }
    }

    private static LineCropKey ComputeCropKey(byte[] frameBgr, int frameStride, Rectangle line)
    {
        var width = line.Width;
        var height = line.Height;
        ulong hash = 14695981039346656037UL;
        var rowStep = Math.Max(1, height / 24);
        var colStep = Math.Max(1, width / 96);
        for (var y = 0; y < height; y += rowStep)
        {
            var rowOffset = (line.Y + y) * frameStride + line.X * 3;
            for (var x = 0; x < width; x += colStep)
            {
                var offset = rowOffset + x * 3;
                hash ^= frameBgr[offset];
                hash *= 1099511628211UL;
                hash ^= frameBgr[offset + 1];
                hash *= 1099511628211UL;
                hash ^= frameBgr[offset + 2];
                hash *= 1099511628211UL;
            }
        }
        return new LineCropKey(width, height, hash);
    }

    private void CacheLineResult(LineCropKey key, CachedLineResult value)
    {
        if (!_lineCache.ContainsKey(key))
        {
            _lineCacheOrder.Enqueue(key);
        }
        _lineCache[key] = value;
        while (_lineCacheOrder.Count > MaxLineCacheEntries)
        {
            var evicted = _lineCacheOrder.Dequeue();
            _lineCache.Remove(evicted);
        }
    }

    private static byte MedianFromHistogram(ReadOnlySpan<int> histogram, int middle)
    {
        var cumulative = 0;
        for (var value = 0; value < 256; value++)
        {
            cumulative += histogram[value];
            if (cumulative > middle)
            {
                return (byte)value;
            }
        }
        return 0;
    }

    private static float[] BuildDetLut(float mean, float std)
    {
        var lut = new float[256];
        for (var i = 0; i < 256; i++)
        {
            lut[i] = (i / 255f - mean) / std;
        }
        return lut;
    }

    private static float[] BuildRecLut()
    {
        var lut = new float[256];
        for (var i = 0; i < 256; i++)
        {
            lut[i] = i / 127.5f - 1f;
        }
        return lut;
    }

    private static SessionOptions CreateSessionOptions()
    {
        // Use a modest fraction of logical cores (2-3) with spinning disabled so OCR runs
        // significantly faster while keeping CPU utilization low alongside the game.
        var intraThreads = Math.Clamp(Environment.ProcessorCount / 4, 2, 3);
        var options = new SessionOptions
        {
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = intraThreads,
            InterOpNumThreads = 1,
            // Keep the CPU arena for low-latency reuse, but do not retain a fixed
            // memory pattern for three models whose chat-line widths vary heavily.
            EnableCpuMemArena = true,
            EnableMemoryPattern = false,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return options;
    }

    private static bool HasReadableText(string text) =>
        text.Count(char.IsLetterOrDigit) >= 2;

    private static bool TouchesTopEdge(Rectangle bounds, int imageHeight)
    {
        var edgeTolerance = Math.Max(1, imageHeight / 80);
        return bounds.Top <= edgeTolerance;
    }

    private static int RoundToNearest(double value, int multiple) =>
        Math.Max(multiple, (int)Math.Round(value / multiple) * multiple);

    private static int RoundUp(int value, int multiple) =>
        Math.Max(multiple, ((value + multiple - 1) / multiple) * multiple);

    private sealed record DetectionComponent(int Left, int Top, int Right, int Bottom);
    private readonly record struct LineCropKey(int Width, int Height, ulong Hash);
    private sealed record CachedLineResult(string Text, float Confidence, OcrColorEvidence? ColorEvidence);
}
