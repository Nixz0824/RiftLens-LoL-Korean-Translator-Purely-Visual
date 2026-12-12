using System.Text.RegularExpressions;
using RiftLens.Models;

namespace RiftLens.Services;

/// <summary>
/// Transforms structured subtitle/summary text into natural, teammate-like spoken
/// phrasing right before TTS synthesis:
/// 1. Suppresses repetitive "Speaker says," prefixes when the same player speaks again shortly.
/// 2. Softens stiff prefixes according to urgency (urgent alert vs casual chat).
/// 3. Expands timestamps, cooldowns, and residual LoL shorthand into pronounceable speech.
/// </summary>
public static partial class SpokenTextNaturalizer
{
    private static readonly TimeSpan SameSpeakerSuppressionWindow = TimeSpan.FromSeconds(10);

    public static NaturalizedSpeech PrepareForSpeech(
        string text,
        AppLanguage language,
        int priority,
        ref string? lastSpeaker,
        ref DateTimeOffset lastSpokenAtUtc,
        DateTimeOffset nowUtc)
    {
        var raw = (text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new NaturalizedSpeech(string.Empty, null, null);
        }

        var (speaker, body) = ExtractSpeakerPrefix(raw, language);
        var repeatSpeaker = !string.IsNullOrEmpty(speaker)
            && string.Equals(speaker, lastSpeaker, StringComparison.OrdinalIgnoreCase)
            && nowUtc - lastSpokenAtUtc <= SameSpeakerSuppressionWindow;

        string spoken;
        if (!string.IsNullOrEmpty(speaker) && !string.IsNullOrWhiteSpace(body))
        {
            if (repeatSpeaker)
            {
                // Avoid robotic "Ahri says... Ahri says..." repetition within one quick exchange.
                spoken = body;
            }
            else if (language == AppLanguage.English)
            {
                spoken = priority >= 3
                    ? $"{speaker} warns, {body}"
                    : $"{speaker}, {body}";
            }
            else
            {
                var bodyStartsWithVerb = body.StartsWith("提醒", StringComparison.Ordinal)
                    || body.StartsWith("警告", StringComparison.Ordinal)
                    || body.StartsWith("注意", StringComparison.Ordinal);
                spoken = priority >= 3 && !bodyStartsWithVerb
                    ? $"{speaker}提醒，{body}"
                    : priority == 1
                        ? $"{speaker}，{body}"
                        : $"{speaker}说，{body}";
            }
            lastSpeaker = speaker;
            lastSpokenAtUtc = nowUtc;
        }
        else
        {
            spoken = raw;
            if (!string.IsNullOrEmpty(speaker))
            {
                lastSpeaker = speaker;
                lastSpokenAtUtc = nowUtc;
            }
        }

        spoken = ExpandForPronunciation(spoken, language);
        var instruction = BuildStyleInstruction(spoken, language, priority);
        return new NaturalizedSpeech(spoken, speaker, instruction);
    }

    public static string ExpandForPronunciation(string text, AppLanguage language)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        if (language == AppLanguage.Chinese)
        {
            // "12:13" -> "12分13秒" (avoid TTS reading colon awkwardly)
            value = ClockTimeRegex().Replace(value, "$1分$2秒");
            // "20s" / "1.5s" -> "20秒" / "1点5秒"
            value = SecondsRegex().Replace(value, match =>
                match.Groups[1].Value.Replace(".", "点", StringComparison.Ordinal) + "秒");
            // Common residual English LoL tokens pronounced awkwardly by Chinese TTS
            value = ReplaceToken(value, "HP", "血量");
            value = ReplaceToken(value, "MP", "蓝量");
            value = ReplaceToken(value, "CD", "冷却");
            value = ReplaceToken(value, "TP", "传送");
            value = ReplaceToken(value, "ADC", "射手");
            value = ReplaceToken(value, "AD", "射手");
            value = ReplaceToken(value, "SUP", "辅助");
            value = ReplaceToken(value, "JG", "打野");
            value = ReplaceToken(value, "MID", "中路");
            value = ReplaceToken(value, "TOP", "上路");
            value = ReplaceToken(value, "BOT", "下路");
            // Replace stiff separators with natural short spoken pauses
            value = value.Replace(" - ", "，", StringComparison.Ordinal)
                         .Replace("：", "，", StringComparison.Ordinal)
                         .Replace(": ", "，", StringComparison.Ordinal)
                         .Replace("/", "或", StringComparison.Ordinal);
            value = MultiCommaZhRegex().Replace(value, "，");
        }
        else
        {
            value = SecondsRegex().Replace(value, "$1 seconds");
            value = value.Replace(" - ", ", ", StringComparison.Ordinal)
                         .Replace("：", ", ", StringComparison.Ordinal);
        }

        return MultiSpaceRegex().Replace(value, " ").Trim();
    }

    public static string BuildStyleInstruction(string spoken, AppLanguage language, int priority)
    {
        var isQuestion = spoken.Contains('？') || spoken.EndsWith('?');
        if (language == AppLanguage.English)
        {
            if (priority >= 3)
            {
                return "Speak briskly, naturally, and attentively like a teammate calling out an urgent warning on voice chat. Avoid robotic narration.";
            }
            if (isQuestion)
            {
                return "Speak naturally with a light questioning inflection, like a teammate asking a quick question on voice chat.";
            }
            return "Speak casually, concisely, and naturally like a friendly teammate on game voice chat, not like a formal announcer.";
        }

        if (priority >= 3)
        {
            return "用自然、干脆、略带紧迫感的开黑队友报点语气播报，节奏利落，不要像新闻播音员或机器人念稿。";
        }
        if (isQuestion)
        {
            return "用自然轻松的开黑队友口吻，尾音略带询问感，不要机械朗读。";
        }
        return "用自然、轻松、简短的真人游戏开黑队友口语播报，有自然停顿，不要像播音腔或机器人。";
    }

    private static (string? Speaker, string Body) ExtractSpeakerPrefix(string text, AppLanguage language)
    {
        if (language == AppLanguage.Chinese)
        {
            var match = ChineseSpeakerPrefixRegex().Match(text);
            if (match.Success)
            {
                return (match.Groups[1].Value.Trim(), match.Groups[2].Value.Trim());
            }
        }
        else
        {
            var match = EnglishSpeakerPrefixRegex().Match(text);
            if (match.Success)
            {
                return (match.Groups[1].Value.Trim(), match.Groups[2].Value.Trim());
            }
        }
        return (null, text);
    }

    private static string ReplaceToken(string input, string token, string replacement) =>
        Regex.Replace(
            input,
            $@"(?<![A-Za-z0-9]){Regex.Escape(token)}(?![A-Za-z0-9])",
            replacement,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"^([^\s，,：:]{1,12})说[，,：:\s]+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ChineseSpeakerPrefixRegex();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9 '\-]{1,18}):\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishSpeakerPrefixRegex();

    [GeneratedRegex(@"(?<![0-9:])(\d{1,2}):(\d{2})(?![0-9:])", RegexOptions.CultureInvariant)]
    private static partial Regex ClockTimeRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9.])(\d+(?:\.\d+)?)\s*[sS](?![A-Za-z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex SecondsRegex();

    [GeneratedRegex(@"，{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiCommaZhRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}

public sealed record NaturalizedSpeech(
    string SpokenText,
    string? Speaker,
    string? StyleInstruction);
