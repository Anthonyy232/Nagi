using System.Collections.Concurrent;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Lyrics.Romanization;

public sealed class LyricRomanizationService : ILyricRomanizationService
{
    private readonly IFileSystemService _fileSystem;
    private readonly IRomanizationPackManager _packManager;
    private readonly IReadOnlyList<IRomanizationProvider> _providers;
    private readonly SettingsService _settingsService;

    private readonly ConcurrentDictionary<(string PackId, string Version), object> _rules = new();

    public LyricRomanizationService(
        SettingsService settingsService,
        IRomanizationPackManager packManager,
        IEnumerable<IRomanizationProvider> providers,
        IFileSystemService fileSystem)
    {
        _settingsService = settingsService;
        _packManager = packManager;
        _providers = providers.ToList();
        _fileSystem = fileSystem;
    }

    public async Task<IReadOnlyList<LyricLine>> ApplyRomanizationAsync(IEnumerable<LyricLine> lines, CancellationToken cancellationToken = default)
    {
        var snapshot = lines
            .Select(line => new LyricLine(line.StartTime, line.Text) { TranslatedText = line.TranslatedText, Words = line.Words })
            .ToList();

        if (!_settingsService.Get(LyricsSettings.LyricsRomanization))
            return snapshot;

        var installedPacks = await _packManager.GetInstalledPacksAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (installedPacks.Count == 0) return snapshot;

        var active = new List<(IRomanizationProvider Provider, InstalledRomanizationPack Pack)>();
        foreach (var provider in _providers)
        {
            var pack = installedPacks.FirstOrDefault(p =>
                string.Equals(p.Manifest.EngineId, provider.EngineId, StringComparison.OrdinalIgnoreCase));
            if (pack is not null) active.Add((provider, pack));
        }

        if (active.Count == 0) return snapshot;

        var romanizedByText = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var line in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line.Text)) continue;

            if (!romanizedByText.TryGetValue(line.Text, out var romanized))
            {
                romanized = await RomanizeLineAsync(line.Text, active).ConfigureAwait(false);
                romanizedByText[line.Text] = romanized;
            }

            line.RomanizedText = romanized;
        }

        return snapshot;
    }

    private async ValueTask<string?> RomanizeLineAsync(string text,
        List<(IRomanizationProvider Provider, InstalledRomanizationPack Pack)> active)
    {
        var romanized = text;

        foreach (var (provider, pack) in active)
        {
            if (!provider.Supports(romanized)) continue;

            var result = provider.Romanize(romanized, await GetRulesAsync(provider, pack).ConfigureAwait(false));
            if (!string.IsNullOrWhiteSpace(result)) romanized = result;
        }

        return string.Equals(romanized, text, StringComparison.Ordinal) ? null : romanized;
    }

    private async ValueTask<object> GetRulesAsync(IRomanizationProvider provider, InstalledRomanizationPack pack)
    {
        var key = (pack.Manifest.Id, pack.Manifest.Version);
        if (_rules.TryGetValue(key, out var rules)) return rules;

        rules = await RomanizationPackFiles.LoadRulesAsync(_fileSystem, provider, pack).ConfigureAwait(false);
        _rules[key] = rules;
        return rules;
    }
}
