using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Nagi.Core.Lyrics.Romanization;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class RomanizationBenchmarks
{
    private IRomanizationProvider _provider = null!;
    private object _rules = null!;
    private string[] _lines = [];

    [Params("japanese-hepburn", "korean-revised", "hindi-devanagari")]
    public string Pack { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        _provider = Pack switch
        {
            "japanese-hepburn" => new JapaneseRomanizationProvider(),
            "korean-revised" => new KoreanRomanizationProvider(),
            "hindi-devanagari" => new DevanagariRomanizationProvider(),
            _ => throw new ArgumentOutOfRangeException(nameof(Pack))
        };

        var root = Path.Combine(AppContext.BaseDirectory, "Romanization", Pack);
        _rules = _provider.ParseRules(File.ReadAllText(Path.Combine(root, "data", _provider.RulesFileName)));
        var tests = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(root, "tests", "golden.json")),
            RomanizationJsonContext.Default.ListRomanizationGoldenCase);
        if (tests is not { Count: > 0 } || tests.Any(test => _provider.Romanize(test.Input, _rules) != test.Expected))
            throw new InvalidOperationException($"Romanization rules failed the {Pack} examples.");

        _lines = Enumerable.Range(0, 80).Select(i =>
            string.Join(" ", Enumerable.Range(i, 4).Select(j => tests[j % tests.Count].Input)) + $" {i:D2}").ToArray();
    }

    [Benchmark]
    public int RomanizeSong()
    {
        var length = 0;
        foreach (var line in _lines)
            if (_provider.Supports(line)) length += _provider.Romanize(line, _rules).Length;
        return length;
    }
}
