using Nagi.Core.Library;
using Nagi.Core.Scrobbling;
using System.Text.Json;
using AwesomeAssertions;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using Xunit;

namespace Nagi.Core.Tests.Settings;

public class SettingsServiceTests
{
    [Fact]
    public void Set_NotifiesOnlyWhenTheEffectiveValueChanges()
    {
        var settings = TestSettings.Create();
        var changes = new List<Setting>();
        settings.SettingChanged += changes.Add;

        settings.Set(PlaybackSettings.Volume, -0.5);
        settings.Set(PlaybackSettings.Volume, 0.0);
        settings.Set(PlaybackSettings.IsMuted, false);
        settings.Set(OnlineProviderSettings.LyricsProviders, settings.Get(OnlineProviderSettings.LyricsProviders));
        settings.Set(PlaybackSettings.RepeatMode, RepeatMode.RepeatAll);

        changes.Should().Equal(PlaybackSettings.Volume, PlaybackSettings.RepeatMode);
        settings.Get(PlaybackSettings.Volume).Should().Be(0.0);
    }

    [Fact]
    public void ResetToDefaults_NotifiesChangedSettingsAfterRemovingSavedValues()
    {
        var values = new Dictionary<string, object> { ["ObsoleteSetting"] = true };
        var settings = TestSettings.Create(values);
        settings.Set(PlaybackSettings.VolumeNormalization, true);
        settings.Set(LibrarySettings.IgnoreLeadingArticlesOnSort, false);
        settings.Set(OnlineProviderSettings.FetchOnlineLyrics, OnlineProviderSettings.FetchOnlineLyrics.Default);
        var notifications = new List<string>();
        settings.SettingChanged += setting => notifications.Add($"{setting.Key}:{values.ContainsKey(setting.Key)}");

        settings.ResetToDefaults();

        notifications.Should().BeEquivalentTo("VolumeNormalizationEnabled:False", "IgnoreLeadingArticlesOnSort:False");
        values.Should().NotContainKey("ObsoleteSetting");
        settings.Get(PlaybackSettings.VolumeNormalization).Should().BeFalse();
        settings.Get(LibrarySettings.IgnoreLeadingArticlesOnSort).Should().BeTrue();
    }

    [Fact]
    public void Providers_ReconcileSavedPriorityWithCurrentDefinitionsWithoutRewritingStorage()
    {
        // As older versions saved it, with a name, category and position for each provider.
        const string saved = """
            [{"Id":"NETEASE","DisplayName":"Old","Category":0,"IsEnabled":false,"Order":0},
             {"Id":"netease","DisplayName":"NetEase","Category":0,"IsEnabled":true,"Order":1},
             {"Id":"Removed","DisplayName":"Removed","Category":0,"IsEnabled":true,"Order":2}]
            """;
        var values = new Dictionary<string, object> { ["LyricsServiceProviders"] = saved };
        var settings = TestSettings.Create(values);

        var providers = settings.Get(OnlineProviderSettings.LyricsProviders);

        providers.Should().Equal(new ServiceProviderSetting(ServiceProviderIds.LrcLib),
            new ServiceProviderSetting(ServiceProviderIds.NetEase, IsEnabled: false));
        values["LyricsServiceProviders"].Should().Be(saved);
    }

    [Fact]
    public void Providers_AreSavedAsTheirIdAndEnabledStateInPriorityOrder()
    {
        var values = new Dictionary<string, object>();
        var settings = TestSettings.Create(values);

        settings.Set(OnlineProviderSettings.LyricsProviders,
            [new ServiceProviderSetting(ServiceProviderIds.NetEase, IsEnabled: false), new ServiceProviderSetting(ServiceProviderIds.LrcLib)]);

        values["LyricsServiceProviders"].Should().Be("""[{"Id":"netease","IsEnabled":false},{"Id":"lrclib","IsEnabled":true}]""");
    }

    [Fact]
    public void Providers_MissingFromASavedOrderTakeTheirDefaultSlot()
    {
        var saved = JsonSerializer.Serialize(new[]
        {
            new ServiceProviderSetting(ServiceProviderIds.MusicBrainz),
            new ServiceProviderSetting(ServiceProviderIds.LastFm)
        });
        var settings = TestSettings.Create(new Dictionary<string, object> { ["MetadataServiceProviders"] = saved });

        var providers = settings.Get(OnlineProviderSettings.MetadataProviders);

        // The saved two agree with the default ranking, so every source missing from it lands in its default slot.
        providers.Select(p => p.Id).Should().Equal(OnlineProviderSettings.MetadataProviders.Default.Select(p => p.Id));
    }

    [Fact]
    public void Providers_MissingFromASavedOrderStayBelowSourcesTheUserRankedDifferently()
    {
        // The pre-update default order, which ranked TheAudioDB above Fanart.tv.
        var saved = JsonSerializer.Serialize(new[]
        {
            new ServiceProviderSetting(ServiceProviderIds.MusicBrainz),
            new ServiceProviderSetting(ServiceProviderIds.TheAudioDb),
            new ServiceProviderSetting(ServiceProviderIds.FanartTv),
            new ServiceProviderSetting(ServiceProviderIds.LastFm)
        });
        var settings = TestSettings.Create(new Dictionary<string, object> { ["MetadataServiceProviders"] = saved });

        var ids = settings.Get(OnlineProviderSettings.MetadataProviders).Select(p => p.Id).ToList();

        ids.IndexOf(ServiceProviderIds.TheAudioDb).Should().BeLessThan(ids.IndexOf(ServiceProviderIds.FanartTv));
        ids.IndexOf(ServiceProviderIds.Deezer).Should().BeGreaterThan(ids.IndexOf(ServiceProviderIds.FanartTv));
        ids.IndexOf(ServiceProviderIds.AppleMusic).Should().BeGreaterThan(ids.IndexOf(ServiceProviderIds.FanartTv));
    }

    [Fact]
    public void InvalidStoredValues_FallBackToDefaults()
    {
        var settings = TestSettings.Create(new Dictionary<string, object>
        {
            ["MusicRepeatMode"] = "999",
            ["LyricsServiceProviders"] = "{broken",
            ["PlaybackVolume"] = "loud",
            ["EqualizerSettings"] = "{broken"
        });

        settings.Get(PlaybackSettings.RepeatMode).Should().Be(PlaybackSettings.RepeatMode.Default);
        settings.Get(OnlineProviderSettings.LyricsProviders).Select(provider => provider.Id)
            .Should().Equal(ServiceProviderIds.LrcLib, ServiceProviderIds.NetEase);
        settings.Get(PlaybackSettings.Volume).Should().Be(PlaybackSettings.Volume.Default);
        settings.Get(PlaybackSettings.Equalizer).Should().BeNull();
    }

    [Fact]
    public void ListenBrainzEnabledSince_IsStoredAsUtcTicksWithZeroForUnset()
    {
        var values = new Dictionary<string, object>();
        var settings = TestSettings.Create(values);
        var timestamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        settings.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, timestamp);
        values["ListenBrainzEnabledSinceUtcTicks"].Should().Be(timestamp.Ticks);
        settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().Be(timestamp);

        settings.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, null);
        values["ListenBrainzEnabledSinceUtcTicks"].Should().Be(0L);
        settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
    }

    [Fact]
    public void ExportThenImport_RestoresEveryValueWithItsType_ButNotTheLastFmAuthToken()
    {
        var exported = new Dictionary<string, object>
        {
            ["AppMuteState"] = true,
            ["FadeInDurationMs"] = 3,
            ["ListenBrainzEnabledSinceUtcTicks"] = 638_000_000_000_000_000L,
            ["PlaybackVolume"] = 1.0,
            ["MusicRepeatMode"] = "RepeatAll",
            ["LastFmAuthToken"] = "temporary"
        };
        var snapshot = TestSettings.Create(exported).Export();
        var restored = new Dictionary<string, object> { ["Stale"] = "removed" };

        TestSettings.Create(restored).Import(snapshot);

        exported.Remove("LastFmAuthToken");
        // Boxed values compare by type too, so 1.0 restored as an int would fail.
        restored.Should().Equal(exported);
    }

    [Theory]
    [InlineData("{\"PlaybackVolume\":0.5}")]
    [InlineData("{\"PlaybackVolume\":{\"Type\":\"Double\",\"Value\":\"loud\"}}")]
    [InlineData("{\"When\":{\"Type\":\"DateTimeOffset\",\"Value\":\"2026-01-01\"}}")]
    public void Import_WithAnInvalidSnapshot_ThrowsAndKeepsCurrentSettings(string snapshot)
    {
        var values = new Dictionary<string, object> { ["PlaybackVolume"] = 0.8 };

        TestSettings.Create(values).Invoking(settings => settings.Import(snapshot)).Should().Throw<JsonException>();

        values.Should().Equal(new Dictionary<string, object> { ["PlaybackVolume"] = 0.8 });
    }
}
