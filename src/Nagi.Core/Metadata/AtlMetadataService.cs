using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using ATL;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.Lyrics;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Metadata;

public partial class AtlMetadataService : IMetadataService
{
    private const char AtlMultiValueSeparator = '\u001F';
    private const string ReplayGainTrackGainKey = "REPLAYGAIN_TRACK_GAIN";
    private const string ReplayGainTrackPeakKey = "REPLAYGAIN_TRACK_PEAK";
    private readonly IFileSystemService _fileSystem;
    private readonly IImageProcessor _imageProcessor;
    private readonly ILogger<AtlMetadataService> _logger;
    private readonly IPathConfiguration _pathConfig;
    private readonly SettingsService _settingsService;

    static AtlMetadataService() => ATL.Settings.FileBufferSize = 1024;

    private static ReadWriteOptions TagOptions(bool loadPictures = false) => new()
    {
        DisplayValueSeparator = AtlMultiValueSeparator,
        // ATL splits ID3v2.3 artists on '/' by default, which divides "AC/DC".
        ID3v2_separatev2v3Values = false,
        LoadPicturesOnDemand = !loadPictures
    };

    public AtlMetadataService(IImageProcessor imageProcessor, IFileSystemService fileSystem,
        IPathConfiguration pathConfig, ILogger<AtlMetadataService> logger, SettingsService settingsService)
    {
        _imageProcessor = imageProcessor;
        _fileSystem = fileSystem;
        _pathConfig = pathConfig;
        _logger = logger;
        _settingsService = settingsService;
    }

    private enum MediaAssets { None, Lyrics, All }

    public Task<SongFileMetadata> ExtractMetadataAsync(string filePath, string? baseFolderPath = null,
        bool includeMediaAssets = true, MediaFileFinder? mediaFiles = null) =>
        ReadMetadataAsync(filePath, baseFolderPath, mediaFiles, includeMediaAssets ? MediaAssets.All : MediaAssets.None);

    public async Task<string?> GetLyricsPathAsync(string filePath) =>
        (await ReadMetadataAsync(filePath, null, null, MediaAssets.Lyrics).ConfigureAwait(false)).LrcFilePath;

    private async Task<SongFileMetadata> ReadMetadataAsync(string filePath, string? baseFolderPath, MediaFileFinder? mediaFiles,
        MediaAssets assets)
    {
        var metadata = new SongFileMetadata { FilePath = filePath };
        var splitCharacters = _settingsService.Get(LibrarySettings.ArtistSplitCharacters);
        var genreSplitCharacters = _settingsService.Get(LibrarySettings.GenreSplitCharacters);

        try
        {
            var fileInfo = _fileSystem.GetFileInfo(filePath);
            metadata.FileCreatedDate = fileInfo.CreationTimeUtc;
            metadata.FileModifiedDate = fileInfo.LastWriteTimeUtc;
            metadata.Title = Path.GetFileNameWithoutExtension(filePath);

            mediaFiles = assets == MediaAssets.None ? null : mediaFiles ?? new MediaFileFinder(_fileSystem, _logger);
            var (track, coverPath) = await Task.Run(() =>
                    ReadTrack(filePath, baseFolderPath, assets == MediaAssets.All ? mediaFiles : null))
                .WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);

            if (!IsReadable(track))
            {
                metadata.Failure = ExtractionFailure.UnsupportedFormat;
            }
            else
            {
                PopulateMetadataFromTrack(metadata, track, splitCharacters, genreSplitCharacters);

                if (mediaFiles is not null)
                {
                    try
                    {
                        metadata.LrcFilePath = await GetLrcPathAsync(filePath, fileInfo.LastWriteTimeUtc,
                                metadata.Artists[0], metadata.Album,
                                metadata.Title, track, mediaFiles)
                            .WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        _logger.LogWarning("LRC extraction timed out for file: {FilePath}", filePath);
                    }

                    if (assets == MediaAssets.Lyrics) return metadata;
                    try
                    {
                        (metadata.CoverArtUri, metadata.LightSwatchId, metadata.DarkSwatchId) =
                            await ProcessAlbumArtAsync(track, coverPath, mediaFiles)
                                .WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        _logger.LogWarning("Album art extraction timed out for file: {FilePath}", filePath);
                    }
                }
            }
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Metadata extraction timed out for file: {FilePath}", filePath);
            metadata.Failure = ExtractionFailure.Timeout;
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "File access error during metadata extraction for '{FilePath}'.", filePath);
            metadata.Failure = ExtractionFailure.FileAccess;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied during metadata extraction for '{FilePath}'.", filePath);
            metadata.Failure = ExtractionFailure.AccessDenied;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unexpected error occurred during metadata extraction for '{FilePath}'.",
                filePath);
            metadata.Failure = ExtractionFailure.Unexpected;
        }

        if (metadata.Failure is not null) metadata.NormalizeTags(splitCharacters, genreSplitCharacters);
        return metadata;
    }

    private static void PopulateMetadataFromTrack(SongFileMetadata metadata, Track track, string splitCharacters, string genreSplitCharacters)
    {
        if (Text(track.Title) is { } title) metadata.Title = title;
        metadata.Artists = MultiValues(track.Artist);
        metadata.AlbumArtists = MultiValues(track.AlbumArtist);
        metadata.Album = Text(track.Album);
        metadata.Genres = MultiValues(track.Genre);
        metadata.ArtistSortNames = MultiValues(track.SortArtist);
        metadata.AlbumArtistSortNames = MultiValues(track.SortAlbumArtist);
        metadata.SortTitle = Text(track.SortTitle);
        metadata.AlbumSortTitle = Text(track.SortAlbum);
        metadata.NormalizeTags(splitCharacters, genreSplitCharacters);

        metadata.Duration = TimeSpan.FromSeconds(track.Duration);
        metadata.Year = track.Year > 0 ? track.Year : null;
        metadata.TrackNumber = track.TrackNumber > 0 ? track.TrackNumber : null;
        metadata.TrackCount = track.TrackTotal > 0 ? track.TrackTotal : null;
        metadata.DiscNumber = track.DiscNumber > 0 ? track.DiscNumber : null;
        metadata.DiscCount = track.DiscTotal > 0 ? track.DiscTotal : null;
        metadata.Bpm = track.BPM > 0 ? track.BPM : null;
        metadata.SampleRate = track.SampleRate > 0 ? (int)track.SampleRate : null;
        metadata.Bitrate = track.Bitrate > 0 ? track.Bitrate : null;
        metadata.Channels = track.ChannelsArrangement?.NbChannels > 0 ? track.ChannelsArrangement.NbChannels : null;

        var lyrics = TextNormalizer.Normalize(track.Lyrics?.FirstOrDefault()?.UnsynchronizedLyrics);
        metadata.Lyrics = lyrics is null
            ? null
            : TextNormalizer.Normalize(LyricsLanguagePrefix().Replace(lyrics, string.Empty));

        metadata.Composer = Text(track.Composer);
        metadata.Copyright = Text(track.Copyright);
        metadata.Comment = Text(track.Comment);
        metadata.Conductor = Text(track.Conductor);

        PopulateMusicBrainzIds(metadata, track);

        metadata.Grouping = Text(track.Group);
        if (metadata.Grouping is null && (track.AdditionalFields.TryGetValue("GRP1", out var grouping) ||
            track.AdditionalFields.TryGetValue("CONTENTGROUP", out grouping) ||
            track.AdditionalFields.TryGetValue("GROUPING", out grouping) ||
            track.AdditionalFields.TryGetValue("TIT1", out grouping)))
            metadata.Grouping = Text(grouping);

        metadata.ReplayGainTrackGain = ParseReplayGainValue(GetAdditionalField(track, ReplayGainTrackGainKey));
        metadata.ReplayGainTrackPeak = ParseReplayGainValue(GetAdditionalField(track, ReplayGainTrackPeakKey));

        metadata.Tags = ReadTags(track);
    }

    private static IReadOnlyDictionary<string, string> ReadTags(Track track)
    {
        Dictionary<string, string>? tags = null;
        foreach (var (key, value) in track.AdditionalFields)
        {
            if (SongTags.NormalizeName(key) is { } name && Text(value) is { } text)
                (tags ??= []).TryAdd(name, text.Length > SongTags.MaxValueLength ? text[..SongTags.MaxValueLength] : text);
        }
        return tags is null ? ReadOnlyDictionary<string, string>.Empty : tags;
    }

    private static void PopulateMusicBrainzIds(SongFileMetadata metadata, Track track)
    {
        foreach (var (key, value) in track.AdditionalFields)
        {
            if (key != "UFID" && !key.Contains("MusicBrainz", StringComparison.OrdinalIgnoreCase)) continue;

            // Each format spells these keys differently (MUSICBRAINZ_ALBUMID, "MusicBrainz Album Id",
            // "MusicBrainz/Album Id"), and Picard writes the MP3 recording ID to a UFID frame.
            var name = key == "UFID" && value.StartsWith("http://musicbrainz.org", StringComparison.OrdinalIgnoreCase)
                ? "MUSICBRAINZTRACKID"
                : string.Concat(key.Where(char.IsLetter)).ToUpperInvariant();
            switch (name)
            {
                case "MUSICBRAINZTRACKID":
                    metadata.MusicBrainzTrackId ??= ParseMusicBrainzIds(value).FirstOrDefault();
                    break;
                case "MUSICBRAINZALBUMID" or "MUSICBRAINZRELEASEID":
                    metadata.MusicBrainzReleaseId ??= ParseMusicBrainzIds(value).FirstOrDefault();
                    break;
                case "MUSICBRAINZRELEASEGROUPID":
                    metadata.MusicBrainzReleaseGroupId ??= ParseMusicBrainzIds(value).FirstOrDefault();
                    break;
                case "MUSICBRAINZARTISTID":
                    metadata.MusicBrainzArtistIds = ParseMusicBrainzIds(value);
                    break;
                case "MUSICBRAINZALBUMARTISTID":
                    metadata.MusicBrainzAlbumArtistIds = ParseMusicBrainzIds(value);
                    break;
            }
        }
    }

    private static List<string> ParseMusicBrainzIds(string value) =>
        MusicBrainzIdRegex().Matches(value).Select(match => match.Value.ToLowerInvariant()).ToList();

    // ATL's separator, or null characters ATL leaves in ID3v2.3 frames. Split characters only divide a single value.
    private static IReadOnlyList<string> MultiValues(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return [];
        if (tag.AsSpan().IndexOfAny(AtlMultiValueSeparator, '\0') < 0)
            return TextNormalizer.Normalize(tag) is { } value ? [value] : [];
        return tag.Split([AtlMultiValueSeparator, '\0']).Select(TextNormalizer.Normalize).OfType<string>().ToList();
    }

    private static string? Text(string? tag) =>
        tag.AsSpan().IndexOfAny(AtlMultiValueSeparator, '\0') < 0 ? TextNormalizer.Normalize(tag)
        : MultiValues(tag) is { Count: > 0 } values ? string.Join("; ", values) : null;

    private async Task<(string? Uri, string? Light, string? Dark)> ProcessAlbumArtAsync(
        Track track, string? coverArtPath, MediaFileFinder mediaFiles)
    {
        if (coverArtPath is not null)
        {
            var directoryArt = await mediaFiles.SaveCoverArtAsync(coverArtPath, _imageProcessor).ConfigureAwait(false);
            if (directoryArt.Uri != null) return directoryArt;
        }

        var picture = track.EmbeddedPictures.FirstOrDefault()?.PictureData;
        return picture is { Length: > 0 }
            ? await _imageProcessor.SaveCoverArtAndExtractColorsAsync(picture).ConfigureAwait(false)
            : default;
    }

    // Readable is a property of the format, not the file; ATL reports a damaged file as an unknown format.
    private static bool IsReadable(Track track) =>
        track.AudioFormat.Readable && track.AudioFormat.MainID != Format.UNKNOWN_FORMAT.MainID;

    private static (Track Track, string? CoverPath) ReadTrack(
        string filePath, string? baseFolderPath, MediaFileFinder? artwork)
    {
        var coverPath = artwork?.FindCoverArt(filePath, baseFolderPath);
        var options = TagOptions(loadPictures: artwork is not null && coverPath is null);
        return (new Track(filePath, options), coverPath);
    }

    private async Task<string?> GetLrcPathAsync(string audioFilePath, DateTime audioFileLastWriteTime, string? artist, string? album, string? title, Track track,
        MediaFileFinder mediaFiles)
    {
        if (!mediaFiles.MayHaveCachedLyrics && track.Lyrics?.FirstOrDefault()?.SynchronizedLyrics is not { Count: > 0 })
            return mediaFiles.FindSidecarLyrics(audioFilePath);

        var cache = new LrcCache(_pathConfig.LrcCachePath, audioFilePath);
        var overridePath = cache.OverridePath;
        if (mediaFiles.CachedLyricsExist(overridePath)) return overridePath;

        if (mediaFiles.FindSidecarLyrics(audioFilePath) is { } sidecarPath) return sidecarPath;

        var cachedLrcPath = cache.CachedPath(artist, album, title);

        if (mediaFiles.CachedLyricsExist(cachedLrcPath))
        {
            var cacheLastWriteTime = _fileSystem.GetLastWriteTimeUtc(cachedLrcPath);
            if (cacheLastWriteTime >= audioFileLastWriteTime) return cachedLrcPath;
        }

        try
        {
            return await ExtractAndCacheEmbeddedLrcAsync(track, cachedLrcPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract or cache embedded LRC for '{AudioFilePath}'.", audioFilePath);
            return null;
        }
    }

    private async Task<string?> ExtractAndCacheEmbeddedLrcAsync(Track track, string cachedLrcPath)
    {
        var lyricsInfo = track.Lyrics?.FirstOrDefault();
        if (lyricsInfo == null) return null;

        var syncLyrics = lyricsInfo.SynchronizedLyrics;
        if (syncLyrics == null || syncLyrics.Count == 0) return null;

        var lrcContent = LyricsFormatter.Format(syncLyrics
            .Select(phrase => ((TimeSpan?)TimeSpan.FromMilliseconds(phrase.TimestampStart), (string?)phrase.Text)).ToList());
        if (lrcContent is null) return null;

        await LyricsStorageHelper.SaveAsync(_fileSystem, cachedLrcPath, lrcContent).ConfigureAwait(false);
        return cachedLrcPath;
    }

    public ReplayGainWrite? WriteReplayGain(string filePath, DateTime? expectedModifiedUtc, double gainDb, double peak)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            if (expectedModifiedUtc.HasValue && File.GetLastWriteTimeUtc(stream.SafeFileHandle) != expectedModifiedUtc)
                return null;

            var track = new Track(stream, Path.GetExtension(filePath), TagOptions());
            track.AdditionalFields[ReplayGainTrackGainKey] = FormattableString.Invariant($"{gainDb:F2} dB");
            track.AdditionalFields[ReplayGainTrackPeakKey] = FormattableString.Invariant($"{peak:F6}");
            if (track.Save())
            {
                stream.Flush();
                return new ReplayGainWrite(
                    ParseReplayGainValue(GetAdditionalField(track, ReplayGainTrackGainKey)) ?? gainDb,
                    ParseReplayGainValue(GetAdditionalField(track, ReplayGainTrackPeakKey)) ?? peak,
                    expectedModifiedUtc.HasValue ? File.GetLastWriteTimeUtc(stream.SafeFileHandle) : null,
                    ReadTags(track));
            }
            _logger.LogError("Failed to save ReplayGain tags to file: {FilePath}", filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error writing ReplayGain tags to file: {FilePath}", filePath);
        }
        return new ReplayGainWrite(gainDb, peak);
    }

    private static string? GetAdditionalField(Track track, string key)
    {
        foreach (var (storedKey, value) in track.AdditionalFields)
            if (storedKey.Equals(key, StringComparison.OrdinalIgnoreCase)) return value;

        return null;
    }

    private static double? ParseReplayGainValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var match = ReplayGainNumberRegex().Match(value.Trim());
        if (match.Success && double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        return null;
    }

    // ATL prefixes unsynchronized lyrics with their language, as in "eng||".
    [GeneratedRegex(@"^[a-z]{2,3}\|\|", RegexOptions.IgnoreCase)]
    private static partial Regex LyricsLanguagePrefix();

    [GeneratedRegex(@"^[-+]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][-+]?[0-9]+)?")]
    private static partial Regex ReplayGainNumberRegex();

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase)]
    private static partial Regex MusicBrainzIdRegex();
}
