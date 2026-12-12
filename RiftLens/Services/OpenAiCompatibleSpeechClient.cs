using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RiftLens.Models;

namespace RiftLens.Services;

/// <summary>
/// OpenAI-compatible TTS client (<c>POST /audio/speech</c>) supporting OpenAI TTS
/// as well as local self-hosted neural servers (e.g. sherpa-onnx, Kokoro-FastAPI,
/// CosyVoice, or Edge-TTS proxies) that return MP3 audio.
/// </summary>
public sealed class OpenAiCompatibleSpeechClient : ISpeechSynthesizer, IDisposable
{
    public const string DefaultModel = "tts-1";
    public const string DefaultChineseVoice = "alloy";
    public const string DefaultEnglishVoice = "alloy";

    private readonly HttpClient _httpClient;
    private readonly string _model;
    private readonly string _voice;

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

    public async Task<byte[]> SynthesizeAsync(
        string text,
        int ratePercent,
        AppLanguage language,
        CancellationToken cancellationToken)
    {
        var speed = Math.Clamp(1.0 + ratePercent / 100.0, 0.5, 2.0);
        var resolvedVoice = !string.IsNullOrEmpty(_voice)
            ? _voice
            : (language == AppLanguage.English ? DefaultEnglishVoice : DefaultChineseVoice);
        var payload = new
        {
            model = _model,
            input = text,
            voice = resolvedVoice,
            response_format = "mp3",
            speed = Math.Round(speed, 2)
        };
        using var content = new StringContent(
            JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json");
        using var response = await _httpClient.PostAsync("audio/speech", content, cancellationToken);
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
