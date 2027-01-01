using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using Nagi.Core.Library;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Core.Metadata;
using Nagi.Core.MusicServers;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Playback;
using Nagi.Core.Presence;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using Xunit;

namespace Nagi.Core.Tests.Serialization;

public class JsonFormatTests
{
    private static readonly JsonSerializerOptions RomanizationReflection =
        new(TestJson.Reflection) { PropertyNameCaseInsensitive = true };

    private static readonly JsonSerializerOptions ListenBrainzReflection =
        new(TestJson.Reflection) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static readonly JsonSerializerOptions DiscordReflection = new(TestJson.Reflection)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Dictionary<string, string> Tags = new()
    {
        ["MOOD"] = "Calm",
        ["LABEL"] = "Ünïcödé \"quoted\" <tag> & 日本語 \\ / \t",
        ["CATALOGNUMBER"] = string.Empty
    };

    private static readonly ServerSongMetadata Song = new()
    {
        RemoteId = "a1b2c3",
        FileExtension = "flac",
        CoverArtId = null,
        IsFavorite = true,
        PlayCount = 12,
        LastPlayedUtc = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567),
        AddedUtc = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        FilePath = "server://a1b2c3",
        Title = "Café ☕ \"Live\"",
        Artists = ["Björk", "坂本龍一"],
        Album = null,
        AlbumArtists = ["Björk"],
        Duration = TimeSpan.FromMilliseconds(245_678.9),
        Year = 1997,
        Genres = ["Electronic"],
        TrackNumber = 3,
        DiscNumber = 1,
        SampleRate = 44100,
        Bitrate = 1011,
        Channels = 2,
        Bpm = 128.5,
        ReplayGainTrackGain = -6.25,
        ReplayGainTrackPeak = 0.98765432109876,
        Composer = "Composer, Other",
        Failure = ExtractionFailure.Timeout,
        MusicBrainzTrackId = "8f3471b5-7e6a-48da-86a9-c1c07a0f47ae",
        Tags = new Dictionary<string, string> { ["MOOD"] = "Calm" },
        ArtistSortNames = [null, "Sakamoto, Ryuichi"]
    };

    private static readonly PlaybackState State = new()
    {
        PlaybackQueueTrackIds = [Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7")],
        ShuffledQueueTrackIds = [Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7")],
        ShuffleMode = ShuffleMode.MoreVariety,
        PositionId = null,
        IsLoaded = true
    };

    private static readonly EqualizerSettings Equalizer = new() { PreampDb = 10.5f, BandGains = [1.5f, -3.2f, 0f, 20f, -0.1f] };

    private static readonly RomanizationPackCatalog Catalog = new()
    {
        Version = 2,
        GeneratedAt = new DateTimeOffset(2025, 6, 1, 12, 30, 0, TimeSpan.FromHours(9)),
        Packs =
        [
            new RomanizationPackCatalogEntry
            {
                Id = "japanese",
                DisplayName = "日本語 (Japanese)",
                Language = "ja",
                Script = "Jpan",
                EngineId = "japanese-v1",
                Version = "1.2.0",
                Description = "Kana & kanji \"phrases\"",
                License = "CC-BY-4.0",
                Attribution = "© Contributors <https://example.org>",
                SizeBytes = 123_456_789_012,
                Sha256 = "ABCDEF0123456789",
                DownloadUrl = "https://github.com/x/y/releases/download/romanization-packs/japanese-1.2.0.nagipack"
            }
        ]
    };

    private static readonly DiscordActivity Activity = new()
    {
        State = "Björk",
        Details = "Jóga \"live\"",
        Timestamps = new DiscordTimestamps(1_700_000_000_000, null),
        Assets = new DiscordAssets("https://example.org/cover.jpg", "Homogenic", "nagi", "Nagi"),
        StatusDisplayType = DiscordStatusDisplay.Details
    };

    private static readonly ListenBrainzSubmitPayload Listens = new()
    {
        ListenType = "import",
        Payload =
        [
            new ListenBrainzListen
            {
                ListenedAt = 1_700_000_000,
                TrackMetadata = new ListenBrainzTrackMetadata
                {
                    ArtistName = "Sigur Rós",
                    TrackName = "Hoppípolla",
                    ReleaseName = null,
                    AdditionalInfo = new ListenBrainzAdditionalInfo
                    {
                        RecordingMbid = "8f3471b5-7e6a-48da-86a9-c1c07a0f47ae",
                        TrackNumber = 4,
                        DurationMs = 268_000,
                        MediaPlayer = "Nagi",
                        SubmissionClient = "Nagi",
                        SubmissionClientVersion = "2.0.0.0"
                    }
                }
            }
        ]
    };

    private static readonly Dictionary<string, (Func<string> SourceGenerated, Func<string> Reflection)> WrittenShapes = new()
    {
        ["song tags"] = (
            () => SongTags.Serialize(Tags)!,
            () => JsonSerializer.Serialize<IReadOnlyDictionary<string, string>>(Tags, TestJson.Reflection)),
        ["playback state"] = (
            () => JsonSerializer.Serialize(State, CoreJsonContext.Default.PlaybackState),
            () => JsonSerializer.Serialize(State, TestJson.Reflection)),
        ["equalizer setting"] = (
            () => StoredAfterSet(PlaybackSettings.Equalizer, Equalizer),
            () => JsonSerializer.Serialize<EqualizerSettings?>(Equalizer, TestJson.Reflection)),
        ["provider order setting"] = (
            () => StoredAfterSet(OnlineProviderSettings.LyricsProviders, AlternatelyEnabledLyricsProviders()),
            () => JsonSerializer.Serialize(AlternatelyEnabledLyricsProviders(), TestJson.Reflection)),
        ["settings export"] = (ExportedSettings, ExportedSettingsByReflection),
        ["signed romanization catalog"] = (
            () => Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(Catalog, RomanizationJsonContext.Default.RomanizationPackCatalog)),
            () => Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(Catalog, RomanizationReflection))),
        ["romanization catalog file"] = (
            () => JsonSerializer.Serialize(new RomanizationCatalogEnvelope { Catalog = Catalog, Signature = "c2ln" },
                RomanizationJsonContext.Default.RomanizationCatalogEnvelope),
            () => JsonSerializer.Serialize(new RomanizationCatalogEnvelope { Catalog = Catalog, Signature = "c2ln" },
                RomanizationReflection)),
        ["discord handshake"] = (
            () => JsonSerializer.Serialize(new DiscordIpcClient.DiscordHandshake(1, "1234567890"),
                DiscordIpcClient.DiscordJson.Default.DiscordHandshake),
            () => JsonSerializer.Serialize(new { v = 1, client_id = "1234567890" }, TestJson.Reflection)),
        ["discord activity"] = (
            () => DiscordCommand(Activity),
            () => DiscordCommandByReflection(Activity)),
        ["discord cleared activity"] = (
            () => DiscordCommand(null),
            () => DiscordCommandByReflection(null)),
        ["listenbrainz submission"] = (
            () => JsonSerializer.Serialize(Listens, ListenBrainzScrobblerService.ListenBrainzJson.Default.ListenBrainzSubmitPayload),
            () => JsonSerializer.Serialize(Listens, ListenBrainzReflection))
    };

    private static readonly Dictionary<string, (Func<object?> SourceGenerated, Func<object?> Reflection)> ReadShapes = new()
    {
        ["song tags"] = (
            () => SongTags.Parse(SavedSongTags),
            () => JsonSerializer.Deserialize<Dictionary<string, string>>(
                SavedSongTags, TestJson.Reflection)),
        ["playback state"] = (
            () => JsonSerializer.Deserialize(SavedPlaybackState, CoreJsonContext.Default.PlaybackState),
            () => JsonSerializer.Deserialize<PlaybackState>(SavedPlaybackState, TestJson.Reflection)),
        ["equalizer setting"] = (
            () => TestSettings.Create(new Dictionary<string, object> { ["EqualizerSettings"] = SavedEqualizer })
                .Get(PlaybackSettings.Equalizer),
            () => JsonSerializer.Deserialize<EqualizerSettings?>(SavedEqualizer, TestJson.Reflection)),
        ["provider order setting"] = (
            () => JsonSerializer.Deserialize(SavedProviders, CoreJsonContext.Default.ListServiceProviderSetting),
            () => JsonSerializer.Deserialize<List<ServiceProviderSetting>>(SavedProviders, TestJson.Reflection)),
        ["romanization catalog"] = (
            () => JsonSerializer.Deserialize(SavedCatalog, RomanizationJsonContext.Default.RomanizationCatalogEnvelope),
            () => JsonSerializer.Deserialize<RomanizationCatalogEnvelope>(SavedCatalog, RomanizationReflection)),
        ["romanization manifest"] = (
            () => JsonSerializer.Deserialize(SavedManifest, RomanizationJsonContext.Default.RomanizationPackManifest),
            () => JsonSerializer.Deserialize<RomanizationPackManifest>(SavedManifest, RomanizationReflection))
    };

    private const string SavedSongTags = """{"MOOD":"Calm","LABEL":"\u00DCn\u00EFc \"q\" \u0022x\u0022","EMPTY":""}""";

    private const string SavedPlaybackState = """
        {"PlaybackQueueTrackIds":"W62PD8vZn0ahZXCGdyiVDnlmnnwldN5AlEvgf8H5Cuc=",
         "ShuffledQueueTrackIds":"","ShuffleMode":"Rediscover","PositionId":"7c9e6679-7425-40de-944b-e07fc1f90ae7","IsLoaded":true}
        """;

    private const string SavedEqualizer = """{"PreampDb":10,"BandGains":[1.5,-3.2000000476837158,0,20]}""";

    private const string SavedProviders = """
        [{"Id":"NetEase","IsEnabled":false},{"Id":"LrcLib"},{"Id":"Removed","DisplayName":"Old","Order":2,"IsEnabled":true}]
        """;

    private const string SavedCatalog = """
        {"catalog":{"version":1,"generatedAt":"2025-06-01T12:30:00+09:00","packs":[{"id":"korean","displayName":"한국어",
         "language":"ko","script":"Hang","engineId":"hangul-v1","version":"1.0.0","minAppVersion":"1.5.0.0",
         "sizeBytes":4096,"sha256":"00FF","downloadUrl":"https://example.org/korean.nagipack","unknown":true}]},
         "SIGNATURE":"c2ln"}
        """;

    private const string SavedManifest = """
        {"Id":"devanagari","DisplayName":"Hindi","language":"hi","SCRIPT":"Deva","EngineId":"devanagari-v1","Version":"1.0.1",
         "License":"MIT","Attribution":"Nagi","Extra":[1,2]}
        """;

    public static TheoryData<string> WrittenShapeNames => NamesOf(WrittenShapes.Keys);

    public static TheoryData<string> ReadShapeNames => NamesOf(ReadShapes.Keys);

    [Fact]
    public void ServerSongHash_MatchesSerializedMetadataAcrossRepeatedUses()
    {
        using var hasher = new ServerSongMetadata.Hasher();
        var expected = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Song, TestJson.Reflection)));

        hasher.Compute(Song).Should().Be(expected);
        hasher.Matches(new ServerSongMetadata { RemoteId = "another" }, expected).Should().BeFalse();
        hasher.Matches(Song, expected).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(WrittenShapeNames))]
    public void SourceGeneratedJson_WritesWhatTheReflectionSerializerWrote(string shape)
    {
        var (sourceGenerated, reflection) = WrittenShapes[shape];

        sourceGenerated().Should().Be(reflection());
    }

    [Theory]
    [MemberData(nameof(ReadShapeNames))]
    public void SourceGeneratedJson_ReadsWhatTheReflectionSerializerRead(string shape)
    {
        var (sourceGenerated, reflection) = ReadShapes[shape];

        var read = sourceGenerated();

        read.Should().NotBeNull();
        JsonSerializer.Serialize(read, TestJson.Reflection).Should().Be(JsonSerializer.Serialize(reflection(), TestJson.Reflection));
    }

    [Fact]
    public void SettingsExport_CoversEveryStoredValueType()
    {
        using var exported = JsonDocument.Parse(ExportedSettings());

        exported.RootElement.EnumerateObject().Select(entry => entry.Value.GetProperty("Type").GetString())
            .Should().BeEquivalentTo("Boolean", "Int32", "Int64", "Double", "String");
    }

    private static TheoryData<string> NamesOf(IEnumerable<string> names)
    {
        var data = new TheoryData<string>();
        foreach (var name in names) data.Add(name);
        return data;
    }

    private static string StoredAfterSet<T>(Setting<T> setting, T value)
    {
        var values = new Dictionary<string, object>();
        TestSettings.Create(values).Set(setting, value);
        return (string)values[setting.Key];
    }

    private static List<ServiceProviderSetting> AlternatelyEnabledLyricsProviders() =>
        OnlineProviderSettings.LyricsProviders.Default.Select((provider, index) => provider with { IsEnabled = index % 2 == 0 })
            .ToList();

    private static Dictionary<string, object> StoredValuesOfEveryType() => new()
    {
        [PlaybackSettings.IsMuted.Key] = true,
        [PlaybackSettings.FadeInDurationMs.Key] = 250,
        [ScrobblingSettings.ListenBrainzEnabledSinceUtc.Key] = 638_000_000_000_000_000L,
        [PlaybackSettings.Volume.Key] = 0.1 + 0.2,
        [PlaybackSettings.RepeatMode.Key] = "RepeatAll \"ü\""
    };

    private static string ExportedSettings() => TestSettings.Create(StoredValuesOfEveryType()).Export();

    private static string ExportedSettingsByReflection()
    {
        var values = StoredValuesOfEveryType();
        using var exported = JsonDocument.Parse(ExportedSettings());
        var snapshot = exported.RootElement.EnumerateObject().Select(entry => entry.Name).ToDictionary(key => key, key => new StoredSettingShape(values[key].GetType().Name,
            JsonSerializer.SerializeToElement(values[key], TestJson.Reflection)));
        return JsonSerializer.Serialize(snapshot, TestJson.Reflection);
    }

    private static string DiscordCommand(DiscordActivity? activity) =>
        JsonSerializer.Serialize(
            new DiscordIpcClient.DiscordCommand("SET_ACTIVITY", new DiscordIpcClient.DiscordActivityArgs(4242, activity), "7"),
            DiscordIpcClient.DiscordJson.Default.DiscordCommand);

    private static string DiscordCommandByReflection(DiscordActivity? activity) =>
        JsonSerializer.Serialize(new { cmd = "SET_ACTIVITY", args = new { pid = 4242, activity }, nonce = "7" }, DiscordReflection);

    private sealed record StoredSettingShape(string Type, JsonElement Value);
}
