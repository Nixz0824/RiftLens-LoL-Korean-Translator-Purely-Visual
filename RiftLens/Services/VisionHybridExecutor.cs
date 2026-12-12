using System.Drawing.Imaging;
using RiftLens.Models;

namespace RiftLens.Services;

/// <summary>
/// Runs guarded hybrid Vision + local OCR recognition and merges local
/// geometry/colour evidence with Vision literal transcription.
/// </summary>
internal sealed class VisionHybridExecutor
{
    private readonly BundledOcrService _ocr;
    private readonly IVisionOcrService _visionOcr;
    private readonly VisionOcrPostProcessor _postProcessor;

    public VisionHybridExecutor(
        BundledOcrService ocr,
        IVisionOcrService visionOcr,
        VisionOcrPostProcessor postProcessor)
    {
        _ocr = ocr;
        _visionOcr = visionOcr;
        _postProcessor = postProcessor;
    }

    public async Task<VisionHybridRecognition> RecognizeGivenLocalAsync(
        Bitmap bitmap,
        OcrDocument? localDocument,
        CancellationToken cancellationToken)
    {
        var uploadDecision = VisionUploadGuard.Evaluate(bitmap);
        if (uploadDecision.ShouldBlock)
        {
            return new VisionHybridRecognition(
                localDocument ?? OcrDocument.FromText(string.Empty),
                UsedVision: false,
                UsedLocalEvidence: localDocument is not null,
                VisionError: string.Empty,
                UploadBlocked: true,
                UploadBlockReason: uploadDecision.Reason);
        }

        using var visionBitmap = VisionFramePreparer.Prepare(bitmap);
        try
        {
            var visionDocument = await _visionOcr.RecognizeAsync(visionBitmap, cancellationToken);
            var processed = _postProcessor.Process(bitmap, visionDocument, localDocument);
            return new VisionHybridRecognition(
                processed.Document,
                UsedVision: true,
                UsedLocalEvidence: localDocument is not null,
                VisionError: string.Empty,
                UploadBlocked: false,
                UploadBlockReason: string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (localDocument is not null)
            {
                return new VisionHybridRecognition(
                    localDocument,
                    UsedVision: false,
                    UsedLocalEvidence: true,
                    VisionError: exception.Message,
                    UploadBlocked: false,
                    UploadBlockReason: string.Empty);
            }

            throw;
        }
    }

    public async Task<VisionHybridRecognition> RecognizeHybridAsync(
        Bitmap bitmap,
        int ocrScale,
        CancellationToken cancellationToken)
    {
        var uploadDecision = VisionUploadGuard.Evaluate(bitmap);
        if (uploadDecision.ShouldBlock)
        {
            return new VisionHybridRecognition(
                OcrDocument.FromText(string.Empty),
                UsedVision: false,
                UsedLocalEvidence: false,
                VisionError: string.Empty,
                UploadBlocked: true,
                UploadBlockReason: uploadDecision.Reason);
        }

        using var localBitmap = bitmap.Clone(
            new Rectangle(Point.Empty, bitmap.Size),
            PixelFormat.Format24bppRgb);
        using var visionBitmap = VisionFramePreparer.Prepare(bitmap);
        var localTask = _ocr.RecognizeDetailedAsync(localBitmap, cancellationToken, ocrScale);
        var visionTask = _visionOcr.RecognizeAsync(visionBitmap, cancellationToken);

        OcrDocument? visionDocument = null;
        OcrDocument? localDocument = null;
        Exception? visionError = null;
        try
        {
            visionDocument = await visionTask;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                await localTask;
            }
            catch
            {
                // Both operations share the same cancellation token; wait only
                // so the cloned bitmap is not disposed while local OCR still reads it.
            }
            throw;
        }
        catch (Exception exception)
        {
            visionError = exception;
        }

        try
        {
            localDocument = await localTask;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch when (visionDocument is not null)
        {
            // Vision remains usable if local evidence collection fails.
        }

        if (visionDocument is not null)
        {
            var processed = _postProcessor.Process(bitmap, visionDocument, localDocument);
            return new VisionHybridRecognition(
                processed.Document,
                UsedVision: true,
                UsedLocalEvidence: localDocument is not null,
                VisionError: string.Empty,
                UploadBlocked: false,
                UploadBlockReason: string.Empty);
        }

        if (localDocument is not null)
        {
            return new VisionHybridRecognition(
                localDocument,
                UsedVision: false,
                UsedLocalEvidence: true,
                VisionError: visionError?.Message ?? "unknown Vision error",
                UploadBlocked: false,
                UploadBlockReason: string.Empty);
        }

        throw new InvalidOperationException(
            "Vision OCR and bundled local OCR both failed.",
            visionError);
    }
}

internal sealed record VisionHybridRecognition(
    OcrDocument Document,
    bool UsedVision,
    bool UsedLocalEvidence,
    string VisionError,
    bool UploadBlocked,
    string UploadBlockReason);
