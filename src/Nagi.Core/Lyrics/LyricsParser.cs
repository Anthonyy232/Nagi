using System.Text.RegularExpressions;
using ModernLrc;
using ModernLrc.Model;

namespace Nagi.Core.Lyrics;

public static partial class LyricsParser
{
    public static SongLyrics? Parse(string? rawLyrics)
    {
        if (string.IsNullOrWhiteSpace(rawLyrics)) return null;
        if (rawLyrics.AsSpan().TrimStart().StartsWith("<") && TtmlLyricsParser.Parse(rawLyrics) is { } ttmlLyrics)
            return ttmlLyrics;

        if (rawLyrics.AsSpan().ContainsAny('[', '<') && ParseLrc(rawLyrics) is { } lrcLyrics)
            return lrcLyrics;

        var normalized = rawLyrics.ReplaceLineEndings("\n");
        if (normalized.Contains("\n\n\n", StringComparison.Ordinal))
            normalized = MultipleNewlines().Replace(normalized, "\n\n");
        var plainLines = normalized
            .Split('\n', StringSplitOptions.TrimEntries)
            .Select(text => new LyricLine(TimeSpan.Zero, text))
            .ToList();
        return new SongLyrics(rawLyrics, plainLines, IsSynced: false);
    }

    public static LyricLine? GetCurrentLine(IReadOnlyList<LyricLine> lines, TimeSpan currentTime, ref int searchStartIndex)
    {
        if (lines.Count == 0) return null;

        if (searchStartIndex >= 0 && searchStartIndex < lines.Count)
        {
            var currentLine = lines[searchStartIndex];
            var nextLineStartTime = searchStartIndex + 1 < lines.Count
                ? lines[searchStartIndex + 1].StartTime
                : TimeSpan.MaxValue;

            if (currentLine.StartTime <= currentTime && currentTime < nextLineStartTime) return currentLine;
        }

        var bestMatchIndex = FindLastStartedIndex(lines, currentTime);
        searchStartIndex = bestMatchIndex != -1 ? bestMatchIndex : 0;

        return bestMatchIndex != -1 ? lines[bestMatchIndex] : null;
    }

    private static SongLyrics? ParseLrc(string rawLyrics)
    {
        var document = LrcParser.Parse(rawLyrics).Document;
        var lines = document.Lines;
        if (lines.Count == 0) return null;

        // LRC has no translation syntax, so files commonly repeat the original line's timestamp for it.
        var timedLines = new List<LyricLine>(lines.Count);
        for (var i = 0; i < lines.Count;)
        {
            var timestamp = lines[i].Timestamp;
            string? text = null;
            LrcEnhancedLine? enhanced = null;
            List<string>? translations = null;
            do
            {
                var line = lines[i++];
                var value = line.GetText();
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (text is null)
                {
                    text = value;
                    enhanced = line as LrcEnhancedLine;
                }
                else (translations ??= []).Add(value);
            } while (i < lines.Count && lines[i].Timestamp == timestamp);

            timedLines.Add(new LyricLine(document.GetEffectiveTime(timestamp), text ?? string.Empty)
            {
                TranslatedText = translations is null ? null : string.Join('\n', translations),
                Words = enhanced is null ? [] : GetWords(document, enhanced)
            });
        }
        return new SongLyrics(rawLyrics, timedLines, IsSynced: true);
    }

    private static LyricWord[] GetWords(LrcDocument document, LrcEnhancedLine line)
    {
        var words = new LyricWord[line.Words.Count];
        for (var i = 0; i < words.Length; i++)
        {
            var word = line.Words[i];
            words[i] = new LyricWord(document.GetEffectiveTime(word.Timestamp), word.Text);
        }
        return words;
    }

    private static int FindLastStartedIndex(IReadOnlyList<LyricLine> lines, TimeSpan currentTime)
    {
        var low = 0;
        var high = lines.Count - 1;
        var latestMatchIndex = -1;

        while (low <= high)
        {
            var mid = low + (high - low) / 2;
            if (lines[mid].StartTime <= currentTime)
            {
                latestMatchIndex = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return latestMatchIndex;
    }

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultipleNewlines();
}
