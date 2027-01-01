using Nagi.Core;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Presentation.Shell;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.Presentation.Theme;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Settings;

public class StoredSettingsTests
{
    [Fact]
    public void EverySetting_KeepsItsStoreKey()
    {
        var keys = CoreServiceRegistration.Settings.Concat(PresentationServiceRegistration.Settings)
            .Select(setting => setting.Key).ToList();

        keys.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(
            "PlaybackVolume", "AppMuteState", "MusicShuffleState", "MusicRepeatMode", "RestorePlaybackStateEnabled",
            "EqualizerSettings", "VolumeNormalizationEnabled", "WasapiExclusiveModeEnabled", "AudioOutputDeviceId",
            "FadeOnPlayPauseEnabled", "FadeInDurationMs", "FadeOutDurationMs", "FetchOnlineMetadataEnabled",
            "FetchOnlineLyricsEnabled", "LyricsRomanizationEnabled", "IgnoreLeadingArticlesOnSort",
            "ArtistSplitCharacters", "GenreSplitCharacters", "LyricsServiceProviders", "MetadataServiceProviders",
            "DiscordRichPresenceEnabled", "DiscordHideWhenPausedEnabled", "DiscordDetailsFormat",
            "DiscordStateFormat",
            "ListenBrainzScrobblingEnabled", "ListenBrainzNowPlayingEnabled", "ListenBrainzServerUrl",
            "ListenBrainzEnabledSinceUtcTicks", "LastFmEnabledSinceUtcTicks", "LastFmNowPlayingEnabled",
            "AppTheme", "BackdropMaterial", "DynamicThemingEnabled", "AccentColor", "PlayerBackgroundMaterial",
            "PlayerTintIntensity", "AppLanguage", "PlayerAnimationEnabled", "StartMinimizedEnabled",
            "HideToTrayEnabled", "MinimizeToMiniPlayerEnabled", "ShowCoverArtInTrayFlyout", "NavigationItems",
            "PlayerButtonSettings", "QueueDisplaySettings", "SongListColumns", "ShowSongListHeader", "SongsPerPage",
            "SupportPromptLaunches", "SupportPromptAnswered",
            "RememberWindowSizeEnabled", "LastWindowSize", "RememberWindowPositionEnabled", "LastWindowPosition",
            "RememberPaneStateEnabled", "LastPaneOpen", "SortOrder_Library", "SortOrder_Albums", "SortOrder_Artists",
            "SortOrder_Genres", "SortOrder_Playlists", "SortOrder_FolderView", "SortOrder_AlbumView",
            "SortOrder_ArtistView", "SortOrder_GenreView");
    }

    [Fact]
    public void EverySetting_ExportsItsDefault()
    {
        var declared = CoreServiceRegistration.Settings.Concat(PresentationServiceRegistration.Settings).ToList();
        var values = new Dictionary<string, object>();
        var store = Substitute.For<ISettingsStore>();
        store.Values.Returns(values);
        var settings = new SettingsService(store, declared, NullLogger<SettingsService>.Instance);
        foreach (var setting in declared) SetToDefault(settings, (dynamic)setting);

        using var exported = JsonDocument.Parse(settings.Export());

        exported.RootElement.EnumerateObject().Select(entry => entry.Name).Should().BeEquivalentTo(
            declared.Where(setting => values.ContainsKey(setting.Key)).Select(setting => setting.Key));
    }

    private static void SetToDefault<T>(SettingsService settings, Setting<T> setting) =>
        settings.Set(setting, setting.Default);

    [Fact]
    public void Settings_StoreEnumNamesFlagsWindowSizeAndNormalizedIntensity()
    {
        var values = new Dictionary<string, object>();
        var settings = TestSettings.Create(values);

        settings.Set(ThemeSettings.Theme, AppTheme.Dark);
        settings.Set(ListSettings.SongListColumns, SongListColumns.Title | SongListColumns.Duration);
        settings.Set(ShellSettings.LastWindowSize, (800, 600));
        settings.Set(ListSettings.LibrarySortOrder, SongSortOrder.ArtistAsc);
        settings.Set(ThemeSettings.PlayerTintIntensity, 2.0);

        values["AppTheme"].Should().Be("Dark");
        values["SongListColumns"].Should().Be((int)(SongListColumns.Title | SongListColumns.Duration));
        values["LastWindowSize"].Should().Be("[800,600]");
        values["SortOrder_Library"].Should().Be("ArtistAsc");
        values["PlayerTintIntensity"].Should().Be(1.0);
        settings.Get(ShellSettings.LastWindowSize).Should().Be((800, 600));
    }

    [Theory]
    [InlineData("#8021944B", 128)]
    [InlineData("8021944B", 128)]
    [InlineData("#21944b", 255)]
    [InlineData("21944b", 255)]
    public void AccentColor_ReadsRgbAndArgbHexAndRoundTripsAlpha(string hex, byte alpha)
    {
        var values = new Dictionary<string, object> { ["AccentColor"] = hex };
        var settings = TestSettings.Create(values);
        var expected = new ArgbColor(alpha, 0x21, 0x94, 0x4B);

        settings.Get(ThemeSettings.AccentColor).Should().Be(expected);
        settings.Set(ThemeSettings.AccentColor, expected);
        settings.Get(ThemeSettings.AccentColor).Should().Be(expected);
        settings.Set(ThemeSettings.AccentColor, null);
        settings.Get(ThemeSettings.AccentColor).Should().BeNull();
        values.Should().NotContainKey("AccentColor");
    }

    [Theory]
    [InlineData("#12345")]
    [InlineData("#GG21944B")]
    public void AccentColor_InvalidSavedHexUsesDefault(string hex)
    {
        var settings = TestSettings.Create(new Dictionary<string, object> { ["AccentColor"] = hex });

        settings.Get(ThemeSettings.AccentColor).Should().BeNull();
    }

    [Fact]
    public void Navigation_UsesCanonicalTagsAndCurrentLabelsWhilePreservingOrderAndVisibility()
    {
        var values = new Dictionary<string, object>
        {
            ["NavigationItems"] = JsonSerializer.Serialize(new[]
            {
                new NavigationItemSetting { Tag = "albums", DisplayName = "Old", IsEnabled = false },
                null,
                new NavigationItemSetting { Tag = "ALBUMS", IsEnabled = true },
                new NavigationItemSetting { Tag = "Removed" },
                new NavigationItemSetting { Tag = "Library", DisplayName = "Old", IsEnabled = true },
                new NavigationItemSetting { Tag = "Folders" },
                new NavigationItemSetting { Tag = "Playlists" },
                new NavigationItemSetting { Tag = "Artists" },
                new NavigationItemSetting { Tag = "Genres" },
                new NavigationItemSetting { Tag = "Favorites" }
            }, TestJson.Reflection)
        };
        var settings = TestSettings.Create(values);

        var items = settings.Get(NavigationSettings.NavigationItems);

        items.Select(item => item.Tag).Should().Equal("Albums", "Library", "Folders", "Playlists", "Artists", "Genres", "Insights", "Favorites");
        items.Single(item => item.Tag == "Insights").IsEnabled.Should().BeFalse();
        items[0].IsEnabled.Should().BeFalse();
        items.Should().OnlyContain(item => item.DisplayName != "Old" && item.Icon != AppIcon.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayerButtons_PreserveSavedLayoutAndAddMissingDividerAtItsDefaultPosition(bool hasDivider)
    {
        var saved = new List<PlayerButtonSetting>
        {
            new() { Id = "shuffle", IsEnabled = false, DisplayName = "Old" },
            new() { Id = "Shuffle", IsEnabled = true, DisplayName = "Old" },
            new() { Id = "Removed", DisplayName = "Old" }
        };
        saved.AddRange(new[] { "Previous", "PlayPause", "Next", "Repeat", "Lyrics", "Queue", "Volume" }
            .Select(id => new PlayerButtonSetting { Id = id, IsEnabled = true, DisplayName = "Old" }));
        if (hasDivider) saved.Insert(0, new PlayerButtonSetting { Id = "Separator", IsEnabled = false, DisplayName = "Old" });
        var settings = TestSettings.Create(new Dictionary<string, object>
        { ["PlayerButtonSettings"] = JsonSerializer.Serialize(saved, TestJson.Reflection) });

        var buttons = settings.Get(PlayerSettings.PlayerButtons);

        buttons.Select(button => button.Id).Should().Equal(hasDivider
            ? ["Separator", "Shuffle", "Previous", "PlayPause", "Next", "Repeat", "Lyrics", "Queue", "FullScreen", "Volume"]
            : ["Shuffle", "Previous", "PlayPause", "Next", "Repeat", "Separator", "Lyrics", "Queue", "FullScreen", "Volume"]);
        buttons.Single(button => button.Id == "Shuffle").IsEnabled.Should().BeFalse();
        buttons.Single(button => button.Id == "Separator").IsEnabled.Should().Be(!hasDivider);
        buttons.Should().OnlyContain(button => button.DisplayName != "Old");
    }

    [Fact]
    public void PaneState_StoresAnOptionalBoolean()
    {
        var values = new Dictionary<string, object> { ["LastPaneOpen"] = "false" };
        var settings = TestSettings.Create(values);

        settings.Get(NavigationSettings.LastPaneOpen).Should().BeNull();
        settings.Set(NavigationSettings.LastPaneOpen, false);
        settings.Get(NavigationSettings.LastPaneOpen).Should().BeFalse();
        settings.Set(NavigationSettings.LastPaneOpen, true);
        values["LastPaneOpen"].Should().BeOfType<bool>().Which.Should().BeTrue();
        settings.Get(NavigationSettings.LastPaneOpen).Should().BeTrue();
        settings.Set(NavigationSettings.LastPaneOpen, null);
        values.Should().NotContainKey("LastPaneOpen");
        settings.Get(NavigationSettings.LastPaneOpen).Should().BeNull();
    }
}
