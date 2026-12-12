using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RiftLens.Models;

namespace RiftLens.Services;

/// <summary>
/// OpenAI-compatible TTS client (<c>POST /audio/speech</c>) supporting expressive LLM TTS
/// endpoints (such as OpenAI <c>gpt-4o-mini-tts</c>, Doubao/CosyVoice/MiniMax compatible gateways)
/// as well as local self-hosted neural servers (e.g. Kokoro-FastAPI, sherpa-onnx).
/// Automatically downgrades the optional <c>instructions</c> field on HTTP 400/422.
/// </summary>
public sealed class OpenAiCompatibleSpeechClient : ISpeechSynthesizer, IDisposable
{
    public const string DefaultModel = "FunAudioLLM/CosyVoice2-0.5B";
    public const string DefaultChineseVoice = "FunAudioLLM/CosyVoice2-0.5B:alex";
    public const string DefaultEnglishVoice = "alloy";

    private readonly HttpClient _httpClient;
    private readonly string _model;
    private readonly string _voice;
    private int _omitInstructions;

    public OpenAiCompatibleSpeechClient(
        string baseUrl,
        string? apiKey = null,
        string? model = null,
        string? voice = null,
        HttpMessageHandler? handler = null)
    {
        _httpClient = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            }, disposeHandler: true)
            : new HttpClient(handler, disposeHandler: true);
        _httpClient.Timeout = TimeSpan.FromSeconds(10);
        _httpClient.BaseAddress = NormalizeBaseAddress(baseUrl);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
        _model = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
        _voice = string.IsNullOrWhiteSpace(voice) ? string.Empty : voice.Trim();
    }

    public Task<byte[]> SynthesizeAsync(
        string text,
        int ratePercent,
        AppLanguage language,
        CancellationToken cancellationToken) =>
        SynthesizeAsync(new SpeechSynthesisRequest(text, ratePercent, language), cancellationToken);

    public async Task<byte[]> SynthesizeAsync(
        SpeechSynthesisRequest request,
        CancellationToken cancellationToken)
    {
        var speed = Math.Clamp(1.0 + request.RatePercent / 100.0, 0.5, 2.0);
        var resolvedVoice = !string.IsNullOrEmpty(_voice)
            ? _voice
            : (request.Language == AppLanguage.English ? DefaultEnglishVoice : DefaultChineseVoice);
        var payload = new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["input"] = request.Text,
            ["voice"] = resolvedVoice,
            ["response_format"] = "mp3",
            ["speed"] = Math.Round(speed, 2)
        };
        if (Volatile.Read(ref _omitInstructions) == 0 && !string.IsNullOrWhiteSpace(request.StyleInstruction))
        {
            payload["instructions"] = request.StyleInstruction;
        }

        using var response = await SendAsync(payload, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var trimmed = body.Length <= 200 ? body : body[..200] + "…";
            throw new InvalidOperationException($"TTS endpoint returned {(int)response.StatusCode}: {trimmed}");
        }

        var audio = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (audio.Length == 0)
        {
            throw new InvalidOperationException("TTS endpoint returned empty audio.");
        }
        return audio;
    }

    public void Dispose() => _httpClient.Dispose();

    private async Task<HttpResponseMessage> SendAsync(
        Dictionary<string, object?> payload,
        CancellationToken cancellationToken)
    {
        var response = await PostAsync(payload, cancellationToken);
        if (response.IsSuccessStatusCode
            || (int)response.StatusCode is not (400 or 422)
            || !payload.ContainsKey("instructions"))
        {
            return response;
        }

        response.Dispose();
        Volatile.Write(ref _omitInstructions, 1);
        payload.Remove("instructions");
        return await PostAsync(payload, cancellationToken);
    }

    private async Task<HttpResponseMessage> PostAsync(
        Dictionary<string, object?> payload,
        CancellationToken cancellationToken)
    {
        using var content = new StringContent(
            JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json");
        return await _httpClient.PostAsync("audio/speech", content, cancellationToken);
    }

    internal static Uri NormalizeBaseAddress(string baseUrl)
    {
        var trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.EndsWith("/audio/speech", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^"/audio/speech".Length].TrimEnd('/');
        }
        return new Uri(trimmed + "/", UriKind.Absolute);
    }
}
