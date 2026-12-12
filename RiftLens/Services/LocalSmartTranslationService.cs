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
        var sourceLang = DetectSourceLangPair(lockedText, language);
        // Official documented MyMemory free public API (no Google dependency, no CAPTCHA 429).
        var uri = "https://api.mymemory.translated.net/get"
            + $"?q={Uri.EscapeDataString(lockedText)}&langpair={sourceLang}|{targetLang}";
        try
        {
            using var response = await _httpClient.GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseMyMemoryResponse(json);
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

    internal static string? ParseMyMemoryResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            if (doc.RootElement.TryGetProperty("quotaFinished", out var quota)
                && quota.ValueKind == JsonValueKind.True)
            {
                return null;
            }
            if (!doc.RootElement.TryGetProperty("responseData", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("translatedText", out var translated)
                || translated.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            var text = translated.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(text)
                || text.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("PLEASE SELECT", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return WebUtility.HtmlDecode(text).Trim();
        }
        catch
        {
            return null;
        }
    }

    private static string DetectSourceLangPair(string text, AppLanguage targetLanguage)
    {
        var hasHangul = text.Any(ch => ch is >= '\uAC00' and <= '\uD7A3' or >= '\u3130' and <= '\u318F');
        if (hasHangul)
        {
            return "ko";
        }
        var hasHan = text.Any(ch => ch is >= '\u4E00' and <= '\u9FFF');
        if (hasHan && targetLanguage == AppLanguage.English)
        {
            return "zh-CN";
        }
        return targetLanguage == AppLanguage.English ? "ko" : "en";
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
        // Multi-word high-frequency KR server sentences (longest match first)
        new("没闪现了，快撤退", "no flash, fall back", "점멸 빠졌어요 후퇴하세요", "점멸 빠졌어요후퇴하세요"),
        new("小龙前先做视野", "ward around dragon first", "용 앞 시야 먼저 잡아 주세요", "용 앞 시야 먼저 잡아주세요", "용앞시야 먼저 잡아주세요"),
        new("推完中线去下路游走", "pushing mid then roaming bot", "미드 밀고 바텀 로밍 갈게요", "미드밀고바텀로밍갈게요"),
        new("推完线再打小龙", "push wave then dragon", "라인 밀고 용 치자", "라인 밀고 용 먹자", "라인 밀고 용"),
        new("推完线再打大龙", "push wave then baron", "라인 밀고 바론 치자", "라인 밀고 바론"),
        new("小心对面打野抓人", "careful of enemy jungler gank", "상대 정글 갱 조심", "적 정글 갱 조심", "정글 갱 조심"),
        new("小心对面打野", "careful of enemy jungler", "상대 정글 조심해", "상대 정글 조심", "적 정글 조심", "정글 조심해", "정글 조심", "careful jungle"),
        new("对面打野在上路", "enemy jungler is top", "상대 정글 탑", "적 정글 탑", "정글 탑에 있음", "정글 탑쪽"),
        new("对面打野在中路", "enemy jungler is mid", "상대 정글 미드", "적 정글 미드", "정글 미드쪽"),
        new("对面打野在下路", "enemy jungler is bot", "상대 정글 바텀", "적 정글 바텀", "정글 바텀에 있음", "정글 바텀쪽"),
        new("上路集合支援一下", "group top to help", "탑 합류 좀", "탑합류좀"),
        new("中路集合推进", "group mid and push", "미드 모이자", "미드 모여", "미드 다 모여", "group mid"),
        new("下路集合支援一下", "group bot to help", "바텀 합류 좀", "바텀합류좀"),
        new("不要越塔强杀", "don't tower dive", "다이브 하지 마", "다이브 하지마", "무리하게 다이브"),
        new("可以越塔强杀", "we can dive", "다이브 가능", "다이브 칠까", "다이브 하자", "dive"),
        new("别打太激进，稳着打", "play safe, don't overextend", "무리하지 마세요", "무리하지 마", "무리하지마", "사리세요", "사려"),
        new("别被抓单了", "don't get caught", "잘리지 마세요", "잘리지 마", "잘리지마", "짤리지 마"),
        new("保护一下射手", "peel for ADC", "원딜 지켜주세요", "원딜 지켜", "원딜 좀 지켜"),
        new("先秒对面射手", "focus enemy ADC", "원딜 먼저 물어", "원딜 포커싱", "원딜 먼저"),
        new("草丛里有视野小心", "careful of bush", "부쉬 조심", "부시 조심", "부쉬에 있음"),
        new("放个控制守卫", "place a control ward", "핑와 좀 박아", "핑와 박아", "제어 와드"),
        new("用扫描清一下视野", "sweep vision", "렌즈 돌려", "렌즈 좀", "시야 지워"),
        new("先做大龙视野", "ward around baron", "바론 시야 잡아", "바론 시야 먼저", "바론 시야"),
        new("打大龙逼团", "bait baron", "바론 낚시", "바론 훼이크"),
        new("打巢虫", "do voidgrubs", "유충 치자", "유충 먹자", "유충 갑시다", "유충 ㄱㄱ"),
        new("打峡谷先锋", "do rift herald", "전령 치자", "전령 먹자", "전령 갑시다", "전령 ㄱㄱ"),
        new("打厄塔汗", "do atakhan", "아타칸 치자", "아타칸 먹자", "아타칸 ㄱㄱ"),
        new("帮我抢个小龙", "help steal dragon", "용 스틸", "용 뺏어"),
        new("我没惩戒了", "no smite", "강타 없음", "강타 없어요", "스마 없음", "no smite"),
        new("我有惩戒", "have smite", "강타 있음", "강타 있어요", "스마 있음"),
        new("我有传送可以绕后", "have TP for flank", "뒷텔 탈게요", "뒷텔 가능", "텔 있어요", "텔 있음", "tp up"),
        new("我没传送", "no TP", "텔 없음", "텔 없어요", "노텔", "no tp"),
        new("上路没闪现", "top no flash", "탑 노플", "탑 플 없음", "탑 점멸 없음", "top no f"),
        new("中路没闪现", "mid no flash", "미드 노플", "미드 플 없음", "미드 점멸 없음", "mid no f"),
        new("下路没闪现", "bot no flash", "바텀 노플", "바텀 플 없음", "원딜 노플", "bot no f"),
        new("辅助没闪现", "support no flash", "서폿 노플", "서폿 플 없음", "sup no f"),
        new("打野没闪现", "jungle no flash", "정글 노플", "정글 플 없음", "jg no f"),
        new("上路没大招", "top no ult", "탑 노궁", "탑 궁 없음", "top no r"),
        new("中路没大招", "mid no ult", "미드 노궁", "미드 궁 없음", "mid no r"),
        new("下路没大招", "bot no ult", "바텀 노궁", "원딜 노궁", "bot no r"),
        new("辅助没大招", "support no ult", "서폿 노궁", "서폿 궁 없음", "sup no r"),
        new("快撤退", "fall back", "후퇴하세요", "빼세요", "빼자", "뒤로 빼", "빨리 빼", "빼빼"),
        new("先看视野", "check vision first", "시야 먼저", "시야 체크해요", "시야 체크", "시야 좀", "와드 좀", "와드 박아"),
        new("没有视野别进去", "no vision don't facecheck", "시야 없어", "시야 없어요", "시야 없음"),
        new("没闪现了", "no flash", "점멸 빠졌어요", "점멸 빠짐", "점멸 없음", "노플", "플 없음", "플 빠짐", "플 빠졌어요", "no flash", "no f"),
        new("还有闪现", "has flash", "플 있음", "점멸 있음", "has flash"),
        new("没大招了", "no ult", "궁 빠졌어요", "궁 없음", "궁 빠짐", "노궁", "no ult", "no r"),
        new("有大招了", "ult is up", "궁 있음", "궁 있어요", "궁 돔", "r up"),
        new("没蓝了", "out of mana", "마나 없어요", "마나 없어", "마나 없음", "oom"),
        new("血量太低了", "low HP", "피 없어요", "피 없어", "피 없음", "체력 없음"),
        new("技能在冷却", "on cooldown", "쿨타임", "쿨 안 돔", "쿨 없음"),
        new("打小龙", "do dragon", "용 치자", "용 갑시다", "용 먹자", "용 ㄱㄱ", "용 칩시다", "do drake", "do dragon"),
        new("放掉小龙吧", "give up dragon", "용 주자", "용 포기", "용 버려"),
        new("打大龙", "do baron", "바론 치자", "바론 갑시다", "바론 먹자", "바론 ㄱㄱ", "바론 칩시다", "do baron"),
        new("放掉大龙吧", "give up baron", "바론 주자", "바론 포기"),
        new("过来支援一下", "come help", "합류 좀", "좀 와줘", "도와줘", "도와주세요", "백업 좀", "커버 좀", "come help"),
        new("我马上过来", "on my way", "지금 갈게요", "지금 가요", "가는 중", "바로 갈게", "omw"),
        new("我过不去", "can't come", "못 가요", "못 감", "못 가"),
        new("等我一下", "wait for me", "잠깐만요", "잠깐만", "기다려줘", "기다려요", "기다려", "wait"),
        new("控线发育一下", "freeze the wave", "라인 프리징", "프리징 할게", "당겨줘"),
        new("帮忙推一下线", "help shove wave", "라인 같이 밀어", "라인 밀어줘", "라인 좀 밀어", "push wave"),
        new("我先去单带边路", "splitting side lane", "사이드 밀게요", "스플릿 할게요", "사이드 갈게"),
        new("推中路", "push mid", "미드 푸쉬", "미드 푸시", "미드 밀자", "미드 밀어", "push mid"),
        new("推上路", "push top", "탑 푸쉬", "탑 밀자", "탑 밀어", "push top"),
        new("推下路", "push bot", "바텀 푸쉬", "바텀 밀자", "바텀 밀어", "push bot"),
        new("拆防御塔", "take turret", "포탑 밀자", "타워 밀자", "타워 깨자", "포탑 깨자"),
        new("拆水晶", "take inhibitor", "억제기 밀자", "억제기 깨자"),
        new("一波结束比赛", "end the game", "끝내자", "넥서스 치자", "엔딩 ㄱㄱ", "end"),
        new("上路小心", "careful top", "탑 조심해", "탑 조심", "탑조심", "care top"),
        new("中路小心", "careful mid", "미드 조심해", "미드 조심", "미드조심", "care mid"),
        new("下路小心", "careful bot", "바텀 조심해", "바텀 조심", "바텀조심", "care bot"),
        new("上路来抓一下", "gank top", "탑 갱 좀", "탑 와줘", "탑 좀"),
        new("中路来一下", "come mid", "미드 갱 좀", "미드 와줘", "미드 좀", "come mid"),
        new("下路来抓一下", "gank bot", "바텀 갱 좀", "바텀 와줘", "바텀 좀"),
        new("敌方上单不见了", "enemy top missing", "탑 미아", "탑 안보임", "top ss", "top mia"),
        new("敌方中单不见了", "enemy mid missing", "미드 미아", "미드 없음", "미드 안보임", "mid ss", "mid mia"),
        new("敌方下路不见了", "enemy bot missing", "바텀 미아", "바텀 안보임", "bot ss", "bot mia"),
        new("敌方辅助游走了", "enemy support roaming", "서폿 로밍", "서폿 미아", "서폿 올라감"),
        new("对面往上游走了", "enemy roaming top", "위로 올라감", "탑으로 감", "위로 감"),
        new("对面往下游走了", "enemy roaming bot", "아래로 내려감", "바텀으로 감", "아래로 감"),
        new("回城买装备", "recalling to buy", "집 갔다 올게요", "집 갈게요", "템 뽑고 올게요", "집 타이밍", "집 감", "귀환할게"),
        new("先开团", "engage now", "이니시 걸어", "이니시 열어", "먼저 열어", "들어가자"),
        new("可以打", "we can fight", "싸워도 됨", "싸우자", "한타 ㄱㄱ", "한타 하자", "이길 듯", "fight"),
        new("别打先发育", "don't fight, farm", "싸우지 마세요", "싸우지 마", "싸우지마", "천천히 하자", "천천히", "파밍하자", "don't fight"),
        new("打得好", "nice play", "나이스", "잘했어요", "잘함", "굿굿", "굿", "wp", "gj", "nice"),
        new("谢谢", "thanks", "감사합니다", "감사해요", "고마워요", "고마워", "ㄱㅅ", "thx", "ty"),
        new("加油稳住能赢", "keep going, we can win", "할 수 있어요", "할만해요", "이길 수 있어", "화이팅", "파이팅"),
        new("抱歉我的锅", "sorry my bad", "죄송합니다", "죄송해요", "죄송", "ㅈㅅ", "미안해요", "미안", "내 잘못", "mb", "my bad"),
        new("没关系", "no problem", "괜찮아요", "괜찮아", "ㄱㅊ", "np", "nt"),
        new("辛苦了", "good work", "수고하셨습니다", "수고했어요", "수고"),
        new("15分钟投降", "ff at 15", "15 서렌", "15 ㄱ", "15분 서렌", "ff15", "ff 15"),
        new("投降吧", "surrender", "서렌 치자", "서렌", "ㅈㅈ", "ff"),
        new("别投还能打", "don't surrender, winnable", "서렌 하지 마", "포기하지 마", "할만함"),
        new("冲吧", "let's go", "ㄱㄱ", "가자", "고고"),
        new("别上", "no, don't go", "ㄴㄴ", "안돼", "가지마", "가지 마"),
        new("打野差距", "jungle diff", "정글 차이", "정글차이", "jg diff", "jg gap"),
        new("中单差距", "mid diff", "미드 차이", "미드차이", "mid diff", "mid gap"),
        new("上单差距", "top diff", "탑 차이", "탑차이", "top diff", "top gap"),
        new("下路差距", "bot diff", "바텀 차이", "바텀차이", "원딜 차이", "bot diff"),
        new("对局结束", "good game", "gg")
    };

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}
