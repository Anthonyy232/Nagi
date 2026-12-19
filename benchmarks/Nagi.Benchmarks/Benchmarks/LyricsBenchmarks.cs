using System.Text;
using BenchmarkDotNet.Attributes;
using Nagi.Core.Lyrics;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class LyricsBenchmarks
{
    private string _plain = null!;
    private string _lrc = null!;
    private string _enhanced = null!;
    private string _ttml = null!;

    [Params(80, 800)]
    public int Lines;

    [GlobalSetup]
    public void Setup()
    {
        var plain = new StringBuilder();
        var lrc = new StringBuilder();
        var enhanced = new StringBuilder();
        var ttml = new StringBuilder("<tt><body><div>");
        for (var i = 0; i < Lines; i++)
        {
            var start = TimeSpan.FromMilliseconds(i * 2500);
            var first = start.ToString(@"mm\:ss\.fff");
            var second = (start + TimeSpan.FromMilliseconds(1250)).ToString(@"mm\:ss\.fff");
            var text = $"Phrase {i:D4}";
            plain.AppendLine(text);
            lrc.AppendLine($"[{first}]{text}");
            enhanced.AppendLine($"[{first}]<{first}>Phrase <{second}>{i:D4}");
            if (i % 3 == 0) enhanced.AppendLine($"[{first}]Translation {i:D4}");
            ttml.Append($"<p begin=\"{first}\"><span begin=\"{first}\">Phrase</span> <span begin=\"{second}\">{i:D4}</span></p>");
        }

        _plain = plain.ToString().TrimEnd();
        _lrc = lrc.ToString();
        _enhanced = enhanced.ToString();
        _ttml = ttml.Append("</div></body></tt>").ToString();

        var translated = EnhancedLrc();
        var timed = Ttml();
        if (PlainText() is not { IsSynced: false } plainText || plainText.Lines.Count != Lines ||
            Lrc() is not { IsSynced: true } lrcText || lrcText.Lines.Count != Lines ||
            translated?.Lines.Count != Lines || !translated.Lines[0].HasTranslatedText ||
            timed?.Lines.Count != Lines || timed.Lines[^1].Words.Count != 2 || translated.Lines[^1].Words.Count != 2)
            throw new InvalidOperationException("Lyrics fixture lost lines, word timings or translations.");
    }

    [Benchmark]
    public SongLyrics? PlainText() => LyricsParser.Parse(_plain);

    [Benchmark]
    public SongLyrics? Lrc() => LyricsParser.Parse(_lrc);

    [Benchmark]
    public SongLyrics? EnhancedLrc() => LyricsParser.Parse(_enhanced);

    [Benchmark]
    public SongLyrics? Ttml() => LyricsParser.Parse(_ttml);
}
