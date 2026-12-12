using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RiftLens.Models;

namespace RiftLens.Services;

/// <summary>
/// Zero-API-key default translation service for out-of-the-box local use.
/// 1. Resolves champions, official Data Dragon terms, custom_glossary.json, and
///    high-frequency Korean LoL tactical phrases 100% locally in sub-millisecond time.
/// 2. If a local Ollama server is running on 127.0.0.1:11434, uses it for free local LLM translation.
/// 3. For unresolved free-form Korean text without Ollama, optionally uses a zero-key
///    term-locked fallback translator and degrades cleanly to local glossary output if offline.
/// </summary>
public sealed partial class LocalSmartTranslationService : ITranslationService, IDisposable
{
    private readonly HeroDictionary _heroes;
    private readonly bool _allowZeroKeyOnlineFallback;
    private readonly HttpClient _httpClient;
    private readonly LruCache<string, string> _cache = new(256);
    private readonly SemaphoreSlim _ollamaProbeGate = new(1, 1);
    private bool _ollamaProbed;
    private OpenAiCompatibleTranslationService? _ollamaService;
    private string? _ollamaModelName;

    public string ActiveBackendName => _ollamaModelName is not null
        ? $"本地 Ollama ({_ollamaModelName})"
        : _allowZeroKeyOnlineFallback
            ? "免 Key 本地词典 + 轻译"
            : "纯本地词典引擎";

    public LocalSmartTranslationService(
        HeroDictionary heroes,
        bool allowZeroKeyOnlineFallback = true,
        HttpMessageHandler? fallbackHandler = null,
        OpenAiCompatibleTranslationService? preconfiguredOllama = null)
    {
        _heroes = heroes;
        _allowZeroKeyOnlineFallback = allowZeroKeyOnlineFallback;
        _ollamaService = preconfiguredOllama;
        _ollamaProbed = preconfiguredOllama is not null;
        _httpClient = fallbackHandler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            }, disposeHandler: true)
            : new HttpClient(fallbackHandler, disposeHandler: true);
        _httpClient.Timeout = TimeSpan.FromSeconds(4);
    }

    public async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Lines.Count is < 1 or > PlayerTurnAggregator.MaximumLines)
        {
            throw new ArgumentException("A translation request must contain 1–8 lines.", nameof(request));
        }

        // First try fast local deterministic dictionary + LoL phrase translation per line.
        var localLines = new string[request.Lines.Count];
        var unresolvedIndices = new List<int>();
        for (var i = 0; i < request.Lines.Count; i++)
        {
            var translated = TranslateLocally(request.Lines[i], request.Language, _heroes);
            localLines[i] = translated;
            if (HasSignificantResidualSource(translated, request.Language))
            {
                unresolvedIndices.Add(i);
            }
        }

        // If unresolved free-form chat remains, try local Ollama (zero-key, 100% local) first.
        if (unresolvedIndices.Count > 0)
        {
            var ollama = await TryGetOllamaAsync(cancellationToken);
            if (ollama is not null)
            {
                try
                {
                    return await ollama.TranslateAsync(request, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Fall through gracefully if local Ollama times out or fails.
                }
            }
        }

        // Optional zero-key term-locked online fallback for unresolved free-form Korean chat.
        if (unresolvedIndices.Count > 0 && _allowZeroKeyOnlineFallback)
        {
            foreach (var index in unresolvedIndices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var raw = request.Lines[index];
                var fallback = await TryZeroKeyTranslateLineAsync(raw, request.Language, cancellationToken);
                if (!string.IsNullOrWhiteSpace(fallback))
                {
                    localLines[index] = fallback;
                }
            }
        }

        var result = new TranslationResult
        {
            DisplayLines = localLines.ToList(),
            ToxicityFiltered = IsObviousHostility(request.Lines),
            RawText = string.Join("\n", request.Lines)
        };
        LocalSpeechPlanner.Apply(result, request);
        return result;
    }

    public static string TranslateLocally(string line, AppLanguage language, HeroDictionary heroes)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        var text = line.Normalize(NormalizationForm.FormKC).Trim();
        // 1. Replace high-frequency multi-word LoL Korean callout phrases first (longest match),
        //    locking them behind placeholders so later glossary passes never double-replace Chinese output.
        var phraseLocks = new List<(string Token, string Target)>();
        foreach (var phrase in LoLPhrases)
        {
            var target = language == AppLanguage.English ? phrase.English : phrase.Chinese;
            foreach (var alias in phrase.Aliases)
            {
                if (text.Contains(alias, StringComparison.OrdinalIgnoreCase))
                {
                    var token = $"\uE000P{phraseLocks.Count}\uE001";
                    var replaced = ReplaceCaseInsensitive(text, alias, token);
                    if (!string.Equals(replaced, text, StringComparison.Ordinal))
                    {
                        text = replaced;
                        phraseLocks.Add((token, target));
                    }
                }
            }
        }

        // 2. Replace official champion names.
        foreach (var hero in heroes.FindMatches(text))
        {
            var spoken = language == AppLanguage.English ? hero.EnglishName : hero.ChinesePersonal;
            if (!string.IsNullOrWhiteSpace(hero.KoreanName)
                && text.Contains(hero.KoreanName, StringComparison.Ordinal))
            {
                text = text.Replace(hero.KoreanName, spoken, StringComparison.Ordinal);
            }
        }

        // 3. Replace official Data Dragon terms + manual shorthand + user custom_glossary.json.
        text = GameTermGlossary.ReplaceTerms(text, language);

        // 4. Restore locked phrase translations.
        foreach (var (token, target) in phraseLocks)
        {
            text = text.Replace(token, target, StringComparison.Ordinal);
        }

        // 5. Clean spacing around punctuation.
        text = MultiSpaceRegex().Replace(text, " ").Trim();
        return text;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _ollamaService?.Dispose();
        _ollamaProbeGate.Dispose();
    }

    private async Task<OpenAiCompatibleTranslationService?> TryGetOllamaAsync(CancellationToken cancellationToken)
    {
        if (_ollamaProbed)
        {
            return _ollamaService;
        }

        await _ollamaProbeGate.WaitAsync(cancellationToken);
        try
        {
            if (_ollamaProbed)
            {
                return _ollamaService;
            }

            _ollamaProbed = true;
            var discovered = await LocalServiceProbe.TryDetectOllamaAsync(cancellationToken);
            if (discovered is not null)
            {
                _ollamaModelName = discovered.Model;
                _ollamaService = new OpenAiCompatibleTranslationService(
                    discovered.BaseUrl,
                    discovered.Model,
                    "ollama");
            }
            return _ollamaService;
        }
        finally
        {
            _ollamaProbeGate.Release();
        }
    }

    private async Task<string?> TryZeroKeyTranslateLineAsync(
        string rawLine,
        AppLanguage language,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{language}|{rawLine.Trim()}";
        if (_cache.TryGet(cacheKey, out var cached))
        {
            return cached;
        }

        // Lock known champion names before translation so machine translation never mangles hero names.
        var lockedText = rawLine.Normalize(NormalizationForm.FormKC).Trim();
        var placeholders = new List<(string Token, string Value)>();
        foreach (var hero in _heroes.FindMatches(lockedText))
        {
            if (!string.IsNullOrWhiteSpace(hero.KoreanName)
                && lockedText.Contains(hero.KoreanName, StringComparison.Ordinal))
            {
                var token = $"H{placeholders.Count}X";
                var targetName = language == AppLanguage.English ? hero.EnglishName : hero.ChinesePersonal;
                lockedText = lockedText.Replace(hero.KoreanName, token, StringComparison.Ordinal);
                placeholders.Add((token, targetName));
            }
        }

        var targetLang = language == AppLanguage.English ? "en" : "zh-CN";
        var uri = "https://translate.googleapis.com/translate_a/single"
            + $"?client=gtx&sl=auto&tl={targetLang}&dt=t&q={Uri.EscapeDataString(lockedText)}";
        try
        {
            using var response = await _httpClient.GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseGtxResponse(json);
            if (string.IsNullOrWhiteSpace(parsed))
            {
                return null;
            }

            foreach (var (token, value) in placeholders)
            {
                parsed = parsed.Replace(token, value, StringComparison.OrdinalIgnoreCase);
            }
            parsed = GameTermGlossary.ReplaceTerms(parsed, language).Trim();
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                _cache.Set(cacheKey, parsed);
                return parsed;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Network unavailable or blocked: fall back silently to pure local dictionary result.
        }
        return null;
    }

    internal static string? ParseGtxResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            {
                return null;
            }

            var segments = doc.RootElement[0];
            if (segments.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var sb = new StringBuilder();
            foreach (var segment in segments.EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.Array
                    && segment.GetArrayLength() > 0
                    && segment[0].ValueKind == JsonValueKind.String)
                {
                    sb.Append(segment[0].GetString());
                }
            }
            return sb.ToString().Trim();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasSignificantResidualSource(string translated, AppLanguage language)
    {
        var hangulCount = 0;
        foreach (var ch in translated)
        {
            if (ch is >= '\uAC00' and <= '\uD7A3' or >= '\u3130' and <= '\u318F')
            {
                hangulCount++;
            }
        }
        if (hangulCount >= 2)
        {
            return true;
        }
        if (language == AppLanguage.English)
        {
            var hanCount = translated.Count(ch => ch is >= '\u4E00' and <= '\u9FFF');
            if (hanCount >= 2)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsObviousHostility(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Contains("씨발", StringComparison.Ordinal)
                || line.Contains("병신", StringComparison.Ordinal)
                || line.Contains("개새끼", StringComparison.Ordinal)
                || line.Contains("fuck", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string ReplaceCaseInsensitive(string input, string search, string replacement)
    {
        var index = input.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return input;
        }

        // For pure ASCII short tokens (like "gg", "ff", "mid"), require word boundaries.
        var isAscii = search.All(ch => ch < 128);
        var sb = new StringBuilder(input.Length + 16);
        var cursor = 0;
        while (index >= 0)
        {
            var boundaryOk = !isAscii || (
                (index == 0 || !char.IsLetterOrDigit(input[index - 1]))
                && (index + search.Length >= input.Length || !char.IsLetterOrDigit(input[index + search.Length])));
            if (boundaryOk)
            {
                sb.Append(input, cursor, index - cursor);
                sb.Append(replacement);
                cursor = index + search.Length;
                index = input.IndexOf(search, cursor, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                sb.Append(input, cursor, index - cursor + 1);
                cursor = index + 1;
                index = input.IndexOf(search, cursor, StringComparison.OrdinalIgnoreCase);
            }
        }
        sb.Append(input, cursor, input.Length - cursor);
        return sb.ToString();
    }

    private sealed record PhraseRule(string Chinese, string English, params string[] Aliases);

    private static readonly PhraseRule[] LoLPhrases =
    {
        new("没闪现了，快撤退", "no flash, fall back", "점멸 빠졌어요 후퇴하세요", "점멸 빠졌어요후퇴하세요"),
        new("小龙前先做视野", "ward around dragon first", "용 앞 시야 먼저 잡아 주세요", "용 앞 시야 먼저 잡아주세요", "용앞시야 먼저 잡아주세요"),
        new("推完中线去下路游走", "pushing mid then roaming bot", "미드 밀고 바텀 로밍 갈게요", "미드밀고바텀로밍갈게요"),
        new("小心对面打野", "careful of enemy jungler", "상대 정글 조심해", "상대 정글 조심", "적 정글 조심", "정글 조심해", "정글 조심", "careful jungle"),
        new("上路集合支援一下", "group top to help", "탑 합류 좀", "탑합류좀"),
        new("快撤退", "fall back", "후퇴하세요", "빼세요", "빼자", "뒤로 빼"),
        new("先看视野", "check vision first", "시야 먼저", "시야 체크해요", "시야 체크", "와드 좀"),
        new("没闪现了", "no flash", "점멸 빠졌어요", "점멸 빠짐", "노플", "플 없음", "플 빠짐", "no flash", "no f"),
        new("还有闪现", "has flash", "플 있음", "점멸 있음", "has flash"),
        new("没大招了", "no ult", "궁 없음", "궁 빠짐", "노궁", "no ult", "no r"),
        new("打小龙", "do dragon", "용 치자", "용 갑시다", "용 먹자", "용 ㄱㄱ", "do drake", "do dragon"),
        new("打大龙", "do baron", "바론 치자", "바론 갑시다", "바론 먹자", "바론 ㄱㄱ", "do baron"),
        new("过来支援一下", "come help", "합류 좀", "좀 와줘", "도와줘", "백업 좀", "come help"),
        new("上路小心", "careful top", "탑 조심", "탑조심", "care top"),
        new("中路小心", "careful mid", "미드 조심", "미드조심", "care mid"),
        new("下路小心", "careful bot", "바텀 조심", "바텀조심", "care bot"),
        new("中路来一下", "come mid", "미드 좀", "미드 와줘", "come mid"),
        new("敌方中单不见了", "enemy mid missing", "미드 미아", "미드 없음", "mid ss", "mid mia"),
        new("回城补给一下", "recalling", "집 갔다 올게요", "집 갈게요", "집 감"),
        new("打得好", "nice play", "나이스", "잘했어요", "굿", "wp", "gj", "nice"),
        new("抱歉我的锅", "sorry my bad", "죄송해요", "죄송합니다", "죄송", "ㅈㅅ", "미안", "mb", "my bad"),
        new("可以打", "we can fight", "싸워도 됨", "싸우자", "한타 ㄱㄱ", "fight"),
        new("别打先发育", "don't fight, farm", "싸우지 마", "싸우지마", "천천히", "don't fight"),
        new("推中路", "push mid", "미드 푸쉬", "미드 밀자", "push mid"),
        new("15分钟投降", "ff at 15", "15 서렌", "15 ㄱ", "ff15", "ff 15"),
        new("投降吧", "surrender", "서렌", "ㅈㅈ", "ff"),
        new("冲吧", "let's go", "ㄱㄱ", "가자", "고고"),
        new("别上", "no, don't go", "ㄴㄴ", "안돼", "가지마"),
        new("打野差距", "jungle diff", "정글 차이", "정글차이", "jg diff", "jg gap"),
        new("中单差距", "mid diff", "미드 차이", "미드차이", "mid diff", "mid gap"),
        new("上单差距", "top diff", "탑 차이", "탑차이", "top diff", "top gap"),
        new("对局结束", "good game", "gg")
    };

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}
