using System.Text;
using System.Text.Json.Serialization.Metadata;

namespace Nagi.Core.Lyrics.Romanization;

internal sealed class JapaneseRomanizationProvider : RomanizationProvider<JapaneseRomanizationProvider.JapaneseRuleSet>
{
    public override string RulesFileName => "japanese-rules.json";

    public override string EngineId => "japanese-v1";

    protected override JsonTypeInfo<JapaneseRuleSet> RulesJson => RomanizationJsonContext.Default.JapaneseRuleSet;

    public override bool Supports(string text)
    {
        return text.AsSpan().ContainsAnyInRange('\u3040', '\u30FF') || text.AsSpan().ContainsAnyInRange('\u3400', '\u9FFF');
    }

    protected override string Romanize(string text, JapaneseRuleSet rules)
    {
        if (rules.Phrases.TryGetValue(text, out var wholePhrase)) return wholePhrase;

        var builder = new StringBuilder(text.Length * 2);
        var kana = NormalizeKana(text);
        var geminateNext = false;
        var index = 0;

        while (index < text.Length)
        {
            if (rules.Phrases.TryMatchLongest(text.AsSpan(index), out var matchedLength, out var replacement)
                || rules.Sequences.TryMatchLongest(kana.AsSpan(index), out matchedLength, out replacement))
            {
                AppendReplacement(builder, replacement, ref geminateNext);
                index += matchedLength;
                continue;
            }

            var current = text[index];
            if (current is '\u3063' or '\u30C3')
            {
                geminateNext = true;
                index++;
                continue;
            }

            if (current == '\u30FC')
            {
                var vowel = FindLastVowel(builder);
                if (vowel is not null) builder.Append(vowel.Value);
                index++;
                continue;
            }

            if (rules.Characters.TryGetValue(kana[index], out replacement)
                || kana[index] != current && rules.Characters.TryGetValue(current, out replacement))
            {
                AppendReplacement(builder, replacement, ref geminateNext);
            }
            else
            {
                builder.Append(current);
                geminateNext = false;
            }

            index++;
        }

        return NormalizePunctuationSpacing(builder.ToString());
    }

    private static void AppendReplacement(StringBuilder builder, string replacement, ref bool geminateNext)
    {
        if (geminateNext && replacement.Length > 0 && IsGeminationCandidate(replacement[0]))
            builder.Append(replacement[0]);

        builder.Append(replacement);
        geminateNext = false;
    }

    private static string NormalizeKana(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\u30A1', '\u30F6')) return text;
        return string.Create(text.Length, text, static (kana, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                kana[i] = source[i] is >= '\u30A1' and <= '\u30F6' ? (char)(source[i] - 0x60) : source[i];
        });
    }

    private static bool IsGeminationCandidate(char c)
    {
        return char.IsAsciiLetterLower(c) && c is not 'a' and not 'i' and not 'u' and not 'e' and not 'o' and not 'n';
    }

    private static char? FindLastVowel(StringBuilder builder)
    {
        for (var i = builder.Length - 1; i >= 0; i--)
        {
            var c = builder[i];
            if (c is 'a' or 'i' or 'u' or 'e' or 'o') return c;
        }

        return null;
    }

    internal sealed class JapaneseRuleSet
    {
        public RomanizationPatterns Phrases { get; set; } = new();
        public RomanizationPatterns Sequences { get; set; } = new();
        public Dictionary<char, string> Characters { get; set; } = new();
    }
}
