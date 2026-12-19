using Nagi.Core.Library;
using Nagi.Core.Scrobbling;
using System.Text.Json;
using AwesomeAssertions;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Settings;

public class SettingsServiceTests
{
    [Fact]
    public void OpeningSettings_MovesLibVlcVolumeToTheMixerScaleOnce()
    {
        var values = new Dictionary<string, object> { ["AppVolume"] = 0.5 };

        var settings = TestSettings.Create(values);

        settings.Get(PlaybackSettings.Volume).Should().Be(0.125);
        values.Should().NotContainKey("AppVolume");
        settings.Set(PlaybackSettings.Volume, 0.25);
        TestSettings.Create(values).Get(PlaybackSettings.Volume).Should().Be(0.25);
    }

    [Fact]
    public void OpeningSettings_KeepsTheCurrentVolumeAndRemovesAnAbandonedSignInToken()
    {
        var values = new Dictionary<string, object>
        {
            ["PlaybackVolume"] = 0.1,
            ["AppVolume"] = 1.0,
            ["LastFmAuthToken"] = "temporary"
        };

        var settings = TestSettings.Create(values);

        settings.Get(PlaybackSettings.Volume).Should().Be(0.1);
        values.Keys.Should().Equal("PlaybackVolume");
    }

    [Fact]
    public void Import_ConvertsLibVlcVolumeWithoutSavingTheOldKey()
    {
        var values = new Dictionary<string, object>();
        var settings = TestSettings.Create(values);

        settings.Import("""
            {"AppVolume":{"Type":"Double","Value":0.5},"AppMuteState":{"Type":"Boolean","Value":true}}
            """);

        settings.Get(PlaybackSettings.Volume).Should().Be(0.125);
        settings.Get(PlaybackSettings.IsMuted).Should().BeTrue();
        values.Keys.Should().BeEquivalentTo("PlaybackVolume", "AppMuteState");
    }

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
    public void Set_SkipsIdenticalWritesButStoresAnExplicitDefault()
    {
        var values = Substitute.For<IDictionary<string, object>>();
        var volume = PlaybackSettings.Volume;
        values.TryGetValue(volume.Key, out Arg.Any<object?>()).Returns(call =>
        {
            call[1] = 0.5;
            return true;
        });
        var settings = TestSettings.Create(values);

        settings.Set(volume, 0.5);
        settings.Set(PlaybackSettings.IsMuted, PlaybackSettings.IsMuted.Default);

        values.DidNotReceive()[volume.Key] = Arg.Any<object>();
        values.Received(1)[PlaybackSettings.IsMuted.Key] = PlaybackSettings.IsMuted.Default;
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
        const string saved = """
            [null,
             {"Id":"NETEASE","DisplayName":"Old","Category":0,"IsEnabled":false,"Order":0},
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
            new ServiceProviderSetting(ServiceProviderIds.Wikipedia)
        }, TestJson.Reflection);
        var settings = TestSettings.Create(new Dictionary<string, object> { ["MetadataServiceProviders"] = saved });

        var providers = settings.Get(OnlineProviderSettings.MetadataProviders);

        providers.Select(p => p.Id).Should().Equal(OnlineProviderSettings.MetadataProviders.Default.Select(p => p.Id));
    }

    [Theory]
    [InlineData("MetadataServiceProviders",
        """[{"Id":"deezer","IsEnabled":false},{"Id":"lastfm","IsEnabled":true},{"Id":"musicbrainz","IsEnabled":true}]""")]
    [InlineData("LyricsServiceProviders",
        """[{"Id":"netease","IsEnabled":false},{"Id":"lastfm","IsEnabled":true},{"Id":"lrclib","IsEnabled":true}]""")]
    public void Providers_ASavedOrderWithAProviderNagiNoLongerHas_DropsItAndKeepsTheRestInOrder(string key, string saved)
    {
        var settings = TestSettings.Create(new Dictionary<string, object> { [key] = saved });
        var setting = key == "LyricsServiceProviders"
            ? OnlineProviderSettings.LyricsProviders
            : OnlineProviderSettings.MetadataProviders;

        var providers = settings.Get(setting);

        providers.Select(p => p.Id).Should().NotContain("lastfm")
            .And.BeEquivalentTo(setting.Default.Select(p => p.Id));
        var saveOrder = saved.Contains("deezer")
            ? new[] { ServiceProviderIds.Deezer, ServiceProviderIds.MusicBrainz }
            : new[] { ServiceProviderIds.NetEase, ServiceProviderIds.LrcLib };
        providers.Select(p => p.Id).Where(saveOrder.Contains).Should().Equal(saveOrder);
        providers.Single(p => p.Id == saveOrder[0]).IsEnabled.Should().BeFalse();
    }

    [Fact]
    public void Providers_MissingFromASavedOrderStayBelowSourcesTheUserRankedDifferently()
    {
        var saved = JsonSerializer.Serialize(new[]
        {
            new ServiceProviderSetting(ServiceProviderIds.MusicBrainz),
            new ServiceProviderSetting(ServiceProviderIds.TheAudioDb),
            new ServiceProviderSetting(ServiceProviderIds.FanartTv)
        }, TestJson.Reflection);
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

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    public void ListenBrainzEnabledSince_InvalidTicksCanBeReplacedAndReset(long ticks)
    {
        var values = new Dictionary<string, object> { ["ListenBrainzEnabledSinceUtcTicks"] = ticks };
        var settings = TestSettings.Create(values);
        settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
        var timestamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        settings.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, timestamp);
        values["ListenBrainzEnabledSinceUtcTicks"].Should().Be(timestamp.Ticks);
        settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().Be(timestamp);

        settings.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, null);
        values["ListenBrainzEnabledSinceUtcTicks"].Should().Be(0L);
        settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
    }

    [Fact]
    public void ExportThenImport_RestoresOnlyDeclaredValuesWithTheirTypes()
    {
        var exported = new Dictionary<string, object>
        {
            ["AppMuteState"] = true,
            ["FadeInDurationMs"] = 3,
            ["ListenBrainzEnabledSinceUtcTicks"] = 638_000_000_000_000_000L,
            ["PlaybackVolume"] = 1.0,
            ["MusicRepeatMode"] = "RepeatAll"
        };
        var snapshot = TestSettings.Create(new Dictionary<string, object>(exported) { ["Unknown"] = 10 }).Export();
        var restored = new Dictionary<string, object> { ["Stale"] = "removed" };

        TestSettings.Create(restored).Import(snapshot);

        snapshot.Should().NotContain("Unknown");
        restored.Should().Equal(exported);
    }

    [Fact]
    public void Import_IgnoresUndeclaredKeysEvenWhenTheirTypeIsUnknown()
    {
        const string snapshot = """
            {
              "UnknownFlag": { "Type": "Boolean", "Value": true },
              "UnknownDate": { "Type": "DateTimeOffset", "Value": "2026-01-01" },
              "UnknownNumber": 42,
              "ListenBrainzScrobblingEnabled": { "Type": "Boolean", "Value": true }
            }
            """;
        var restored = new Dictionary<string, object>();
        var settings = TestSettings.Create(restored);

        settings.Import(snapshot);

        settings.Get(ScrobblingSettings.ListenBrainzScrobbling).Should().BeTrue();
        restored.Keys.Should().Equal("ListenBrainzScrobblingEnabled");
    }

    [Theory]
    [InlineData("{\"Unknown\":{\"Type\":\"Boolean\",\"Value\":true}}")]
    [InlineData("{\"PlaybackVolume\":0.5}")]
    [InlineData("{\"PlaybackVolume\":{\"Type\":\"Double\",\"Value\":\"loud\"}}")]
    [InlineData("{\"When\":{\"Type\":\"DateTimeOffset\",\"Value\":\"2026-01-01\"}}")]
    [InlineData("{\"PlaybackVolume\":{\"Type\":\"DateTimeOffset\",\"Value\":\"2026-01-01\"}}")]
    [InlineData("{\"PlaybackVolume\":null}")]
    [InlineData("{\"PlaybackVolume\":{\"Type\":\"Double\",\"Value\":1e400}}")]
    [InlineData("{\"AudioOutputDeviceId\":{\"Type\":\"String\",\"Value\":null}}")]
    public void Import_WithAnInvalidSnapshot_ThrowsAndKeepsCurrentSettings(string snapshot)
    {
        var values = new Dictionary<string, object> { ["PlaybackVolume"] = 0.8 };

        TestSettings.Create(values).Invoking(settings => settings.Import(snapshot)).Should().Throw<JsonException>();

        values.Should().Equal(new Dictionary<string, object> { ["PlaybackVolume"] = 0.8 });
    }
}
