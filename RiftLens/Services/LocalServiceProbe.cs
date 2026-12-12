using System.Text.Json;

namespace RiftLens.Services;

/// <summary>
/// Fast, localhost-only probe that discovers already-running local AI services
/// (Ollama for free local LLM translation; Kokoro-FastAPI / CosyVoice / sherpa-onnx
/// gateways for local neural TTS) without ever making external network requests.
/// </summary>
public static class LocalServiceProbe
{
    private static readonly string[] PreferredOllamaPrefixes =
    {
        "qwen3", "qwen2.5", "qwen2", "qwen",
        "deepseek", "gemma3", "gemma2", "llama3", "mistral"
    };

    private static readonly (string Name, string BaseUrl, string DefaultModel, string DefaultVoice)[] LocalTtsCandidates =
    {
        ("Kokoro-FastAPI", "http://127.0.0.1:8880/v1", "kokoro", "zf_xiaoxiao"),
        ("CosyVoice / Local TTS", "http://127.0.0.1:9880/v1", "cosyvoice", "zh-cn"),
        ("OpenAI-Compatible Local TTS", "http://127.0.0.1:5050/v1", "tts-1", "zh-CN-YunxiNeural")
    };

    public static async Task<LocalOllamaDiscovery?> TryDetectOllamaAsync(
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null)
    {
        using var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        client.Timeout = TimeSpan.FromMilliseconds(650);
        try
        {
            using var response = await client.GetAsync("http://127.0.0.1:11434/api/tags", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("models", out var models)
                || models.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var names = new List<string>();
            foreach (var item in models.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    var name = nameEl.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(name)
                        && !name.Contains("embed", StringComparison.OrdinalIgnoreCase))
                    {
                        names.Add(name);
                    }
                }
            }

            if (names.Count == 0)
            {
                return null;
            }

            var chosen = PickPreferredModel(names);
            return new LocalOllamaDiscovery("http://127.0.0.1:11434/v1", chosen);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<LocalTtsDiscovery?> TryDetectLocalTtsAsync(
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null)
    {
        using var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        client.Timeout = TimeSpan.FromMilliseconds(550);
        foreach (var candidate in LocalTtsCandidates)
        {
            try
            {
                var probeUri = candidate.BaseUrl.TrimEnd('/') + "/models";
                using var response = await client.GetAsync(probeUri, cancellationToken);
                if (response.IsSuccessStatusCode || (int)response.StatusCode is 401 or 404 or 405)
                {
                    return new LocalTtsDiscovery(
                        candidate.Name,
                        candidate.BaseUrl,
                        candidate.DefaultModel,
                        candidate.DefaultVoice);
                }
            }
            catch
            {
            }
        }
        return null;
    }

    private static string PickPreferredModel(List<string> names)
    {
        foreach (var prefix in PreferredOllamaPrefixes)
        {
            var match = names.FirstOrDefault(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }
        return names[0];
    }
}

public sealed record LocalOllamaDiscovery(string BaseUrl, string Model);
public sealed record LocalTtsDiscovery(string Name, string BaseUrl, string Model, string Voice);
