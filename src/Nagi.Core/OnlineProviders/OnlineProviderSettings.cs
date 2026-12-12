using Nagi.Core.Settings;

namespace Nagi.Core.OnlineProviders;

public static class OnlineProviderSettings
{
    public static readonly Setting<bool> FetchOnlineMetadata = Setting.Value("FetchOnlineMetadataEnabled", false);
    public static readonly Setting<bool> FetchOnlineLyrics = Setting.Value("FetchOnlineLyricsEnabled", false);

    public static readonly Setting<List<ServiceProviderSetting>> LyricsProviders =
        ServiceProviders("LyricsServiceProviders", ProviderCatalog.All.Where(p => p.Can(ProviderCapabilities.Lyrics)));

    public static readonly Setting<List<ServiceProviderSetting>> MetadataProviders =
        ServiceProviders("MetadataServiceProviders", ProviderCatalog.All.Where(p => !p.Can(ProviderCapabilities.Lyrics)));

    private static Setting<List<ServiceProviderSetting>> ServiceProviders(string key, IEnumerable<OnlineProvider> providers)
    {
        var defaultOrder = providers.Select(provider => provider.Id).ToList();
        List<ServiceProviderSetting> Defaults() => defaultOrder.Select(id => new ServiceProviderSetting(id)).ToList();

        return Setting.Json(key, CoreJsonContext.Default.ListServiceProviderSetting, Defaults, saved =>
        {
            var ranked = saved.Where(p => p is not null)
                .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .Join(defaultOrder, p => p.Id, id => id, (configuration, id) => configuration with { Id = id },
                    StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (var i = 0; i < defaultOrder.Count; i++)
            {
                if (ranked.Any(p => p.Id == defaultOrder[i])) continue;
                var higherRanked = defaultOrder.Take(i).ToHashSet();
                var insertAt = ranked.FindLastIndex(p => higherRanked.Contains(p.Id)) + 1;
                ranked.Insert(insertAt, new ServiceProviderSetting(defaultOrder[i]));
            }

            return ranked;
        });
    }
}
