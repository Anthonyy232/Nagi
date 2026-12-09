namespace Nagi.Core.Lyrics;

public class LyricLine
{
    public LyricLine(TimeSpan startTime, string text)
    {
        StartTime = startTime;
        Text = text;
    }

    public TimeSpan StartTime { get; set; }

    public string Text { get; set; } = string.Empty;

    public string? RomanizedText { get; set; }

    public bool HasRomanizedText => !string.IsNullOrWhiteSpace(RomanizedText);

    public string? TranslatedText { get; set; }

    public bool HasTranslatedText => !string.IsNullOrWhiteSpace(TranslatedText);

    public IReadOnlyList<LyricWord> Words { get; init; } = [];

    public (int SungLength, TimeSpan? NextWordStart) GetSungText(TimeSpan position)
    {
        var sungLength = 0;
        foreach (var word in Words)
        {
            if (word.StartTime > position) return (sungLength, word.StartTime);
            sungLength += word.Text.Length;
        }

        return (sungLength, null);
    }
}
