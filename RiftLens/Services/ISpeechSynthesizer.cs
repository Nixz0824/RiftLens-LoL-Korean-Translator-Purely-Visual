using RiftLens.Models;

namespace RiftLens.Services;

public interface ISpeechSynthesizer
{
    Task<byte[]> SynthesizeAsync(string text, int ratePercent, AppLanguage language,
        CancellationToken cancellationToken);

    Task<byte[]> SynthesizeAsync(SpeechSynthesisRequest request, CancellationToken cancellationToken) =>
        SynthesizeAsync(request.Text, request.RatePercent, request.Language, cancellationToken);
}

public sealed record SpeechSynthesisRequest(
    string Text,
    int RatePercent,
    AppLanguage Language,
    int Priority = 1,
    string? VoicePreset = null,
    string? StyleInstruction = null);
