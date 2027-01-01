using Nagi.Core.Model;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Nagi.Core.Lyrics;
using Nagi.Core.Platform;
using static Nagi.Core.MusicServers.MusicServerHttp;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Nagi.Core.MusicServers;

// Jellyfin 12 disables older token formats by default. Use MediaBrowser headers and ApiKey for streams.
internal sealed partial class JellyfinClient : IMusicServerClient
{
    private const string SongFields = "Genres,DateCreated,MediaSources,ProviderIds,Path,People";
    private static readonly Version MinimumVersion = new(10, 11);

    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;
    private readonly string _userId;
    private readonly string _accessToken;
    private readonly string _authorizationParameters;
    private ServerSongPageCache _songPages = new();
    private ServerPlaylistCache _playlistCache = new();

    public JellyfinClient(HttpClient httpClient, string baseUrl, string userId, string accessToken,
        JellyfinClientIdentity identity)
    {
        _httpClient = httpClient;
        _baseUrl = baseUrl;
        _userId = userId;
        _accessToken = accessToken;
        _authorizationParameters = $"{AuthorizationParameters(identity)}, Token=\"{Quote(accessToken)}\"";
    }

    internal static async Task<ServerSignIn> SignInAsync(HttpClient httpClient, MusicServer server, string password,
        JellyfinClientIdentity identity)
    {
        var baseUrl = server.BaseUrl;
        using var publicInfoRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/System/Info/Public");
        var info = await SendAnonymousAsync(httpClient, publicInfoRequest, JellyfinJson.Default.PublicSystemInfo, baseUrl, identity).ConfigureAwait(false);
        if (!IsSupported(info.Version))
            throw new MusicServerException(MusicServerError.ServerTooOld, $"{baseUrl} runs Jellyfin {info.Version}.");

        using var signInRequest = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/Users/AuthenticateByName")
        {
            Content = JsonContent.Create(new AuthenticateByName(server.UserName, password), JellyfinJson.Default.AuthenticateByName)
        };
        var result = await SendAnonymousAsync(httpClient, signInRequest, JellyfinJson.Default.AuthenticationResult, baseUrl, identity).ConfigureAwait(false);

        var client = new JellyfinClient(httpClient, baseUrl, result.User.Id, result.AccessToken, identity);
        if ((await client.GetMusicLibraryIdsAsync(CancellationToken.None).ConfigureAwait(false)).Count == 0)
        {
            await client.SignOutAsync(CancellationToken.None).ConfigureAwait(false);
            throw new MusicServerException(MusicServerError.NoMusicLibrary, $"{server.UserName} can't see a music library on {baseUrl}.");
        }

        return new ServerSignIn(ServerName(info.ServerName, baseUrl), server.UserName, result.User.Id, result.AccessToken);
    }

    public async IAsyncEnumerable<IReadOnlyList<ServerSongMetadata>> GetSongsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var previous = _songPages;
        var updated = new ServerSongPageCache();
        foreach (var libraryId in await GetMusicLibraryIdsAsync(cancellationToken).ConfigureAwait(false))
        {
            int? total = null;
            for (var start = 0; ; start += PageSize)
            {
                var key = (libraryId, start);
                var cached = previous.Find(key);
                var page = await SendCoreAsync(HttpMethod.Get,
                    $"/Items?userId={_userId}&parentId={libraryId}&includeItemTypes=Audio&recursive=true" +
                    $"&fields={SongFields}&enableUserData=true&enableImageTypes=Primary&imageTypeLimit=1" +
                    $"&sortBy=SortName&startIndex={start.ToString(CultureInfo.InvariantCulture)}" +
                    $"&limit={PageSize.ToString(CultureInfo.InvariantCulture)}&enableTotalRecordCount={(start == 0 ? "true" : "false")}",
                    (response, token) => updated.ReadAsync(key, response, cached, JellyfinJson.Default.ItemsResult,
                        (message, ct) => ReadRequiredEndpointAsync(message, JellyfinJson.Default.ItemsResult, _baseUrl, ct), token),
                    cancellationToken, cached?.Tag).ConfigureAwait(false);

                if (start == 0) total = page.TotalRecordCount;
                var items = page.RequireItems(_baseUrl, start);
                var end = start + items.Count;
                if (total is { } expected && (end > expected || end < expected && items.Count < PageSize))
                    throw IncompleteListing(_baseUrl, "Items");

                yield return items.Select(ToMetadata).ToList();
                if (items.Count < PageSize || end == total) break;
            }
        }
        _songPages = updated;
    }

    public async Task<IReadOnlyList<ServerPlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken, Action<int, int>? reportProgress = null)
    {
        var listed = await GetAllItemsAsync(
            $"/Items?userId={_userId}&includeItemTypes=Playlist&mediaTypes=Audio&recursive=true&fields=DateCreated&enableUserData=false",
            cancellationToken).ConfigureAwait(false);
        var playlists = new List<ServerPlaylist>(listed.Count);
        var previous = _playlistCache;
        var updated = new ServerPlaylistCache();
        for (var index = 0; index < listed.Count; index++)
        {
            reportProgress?.Invoke(index + 1, listed.Count);
            var summary = listed[index];
            var playlist = await GetPlaylistAsync(summary, previous.Find(summary.Id), updated, cancellationToken)
                .ConfigureAwait(false);
            if (playlist is not null) playlists.Add(playlist);
        }

        _playlistCache = updated;
        return playlists;
    }

    private Task<ServerPlaylist?> GetPlaylistAsync(JellyfinItem summary, ServerPlaylistCache.Entry? previous,
        ServerPlaylistCache updated, CancellationToken cancellationToken) =>
        SendCoreAsync<ServerPlaylist?>(HttpMethod.Get,
            $"/Playlists/{Uri.EscapeDataString(summary.Id)}/Items?userId={_userId}&enableImages=false&enableUserData=false",
            async (response, token) =>
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                IReadOnlyList<string> ids;
                if (response.StatusCode == HttpStatusCode.NotModified && previous is not null)
                {
                    ids = previous.Playlist.SongIds;
                }
                else
                {
                    var songs = await ReadAsync(response, JellyfinJson.Default.PlaylistItems, _baseUrl, token).ConfigureAwait(false);
                    if (songs.Items is null || songs.TotalRecordCount is { } count && count != songs.Items.Count ||
                        songs.Items.Exists(song => string.IsNullOrWhiteSpace(song.Id)))
                        throw IncompleteListing(_baseUrl, "Playlists");
                    ids = songs.Items.ConvertAll(song => song.Id).AsReadOnly();
                }

                var playlist = new ServerPlaylist(summary.Id, summary.Name ?? string.Empty, summary.DateCreated?.UtcDateTime, ids);
                updated.Remember(playlist, response, previous);
                return playlist;
            }, cancellationToken, previous?.Tag);

    public Task<byte[]?> GetCoverArtAsync(string coverArtId, CancellationToken cancellationToken) =>
        SendCoreAsync(HttpMethod.Get,
            $"/Items/{Uri.EscapeDataString(coverArtId)}/Images/Primary?maxWidth={CoverSize.ToString(CultureInfo.InvariantCulture)}&quality=90",
            ReadCoverArtAsync, cancellationToken);

    private async Task<byte[]?> ReadCoverArtAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(response, _baseUrl);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public Uri GetStreamUri(string songId) =>
        new($"{_baseUrl}/Audio/{Uri.EscapeDataString(songId)}/stream?static=true&ApiKey={Uri.EscapeDataString(_accessToken)}");

    public Task CheckSongAsync(string songId, CancellationToken cancellationToken) =>
        SendForStatusAsync(HttpMethod.Get, $"/Items/{Uri.EscapeDataString(songId)}?userId={_userId}", cancellationToken);

    public async Task<string?> GetLyricsAsync(string songId, CancellationToken cancellationToken)
    {
        var result = await GetOptionalAsync(JellyfinJson.Default.LyricsResult,
            $"/Audio/{Uri.EscapeDataString(songId)}/Lyrics", cancellationToken).ConfigureAwait(false);
        var lines = result?.Lyrics;
        return lines is null
            ? null
            : LyricsFormatter.Format(lines.Select(line =>
                (line.Start is { } ticks ? TimeSpan.FromTicks(ticks) : (TimeSpan?)null, line.Text)).ToList());
    }

    public Task ReportPlayedAsync(string songId, DateTime playedUtc, CancellationToken cancellationToken)
    {
        var datePlayed = playedUtc.ToString("O", CultureInfo.InvariantCulture);
        return SendForStatusAsync(HttpMethod.Post,
            $"/UserPlayedItems/{Uri.EscapeDataString(songId)}?userId={_userId}&datePlayed={Uri.EscapeDataString(datePlayed)}",
            cancellationToken);
    }

    public async Task SetFavoriteAsync(IReadOnlyCollection<string> songIds, bool isFavorite, CancellationToken cancellationToken)
    {
        var method = isFavorite ? HttpMethod.Post : HttpMethod.Delete;
        foreach (var songId in songIds)
        {
            await SendForStatusAsync(method,
                $"/UserFavoriteItems/{Uri.EscapeDataString(songId)}?userId={_userId}", cancellationToken, allowMissing: true)
                .ConfigureAwait(false);
        }
    }

    public Task SignOutAsync(CancellationToken cancellationToken) =>
        SendForStatusAsync(HttpMethod.Post, "/Sessions/Logout", cancellationToken);

    private async Task<List<string>> GetMusicLibraryIdsAsync(CancellationToken cancellationToken)
    {
        var views = await GetAllItemsAsync($"/UserViews?userId={_userId}", cancellationToken)
            .ConfigureAwait(false);
        return views.Where(view => string.Equals(view.CollectionType, "music", StringComparison.OrdinalIgnoreCase))
            .Select(view => view.Id).ToList();
    }

    private Task SendForStatusAsync(HttpMethod method, string pathAndQuery, CancellationToken cancellationToken,
        bool allowMissing = false) =>
        SendCoreAsync(method, pathAndQuery, (response, _) =>
        {
            if (!allowMissing || response.StatusCode != HttpStatusCode.NotFound) EnsureSuccess(response, _baseUrl);
            return Task.FromResult(response.StatusCode);
        }, cancellationToken);

    private async Task<List<JellyfinItem>> GetAllItemsAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        var result = await SendCoreAsync(HttpMethod.Get, pathAndQuery,
            (response, token) => ReadRequiredEndpointAsync(response, JellyfinJson.Default.ItemsResult, _baseUrl, token),
            cancellationToken).ConfigureAwait(false);
        var items = result.RequireItems(_baseUrl, 0);
        if (result.TotalRecordCount is { } count && count != items.Count)
            throw IncompleteListing(_baseUrl, "Items");
        return items;
    }

    private Task<T?> GetOptionalAsync<T>(JsonTypeInfo<T> answer, string pathAndQuery, CancellationToken cancellationToken)
        where T : class =>
        SendCoreAsync(HttpMethod.Get, pathAndQuery, async (response, token) =>
            response.StatusCode == HttpStatusCode.NotFound
                ? null
                : await ReadAsync(response, answer, _baseUrl, token).ConfigureAwait(false), cancellationToken);

    private static Task<T> SendAnonymousAsync<T>(HttpClient httpClient, HttpRequestMessage request,
        JsonTypeInfo<T> answer, string baseUrl, JellyfinClientIdentity identity)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("MediaBrowser", AuthorizationParameters(identity));
        return MusicServerHttp.SendAsync(httpClient, request, baseUrl,
            (response, token) => ReadRequiredEndpointAsync(response, answer, baseUrl, token), CancellationToken.None);
    }

    private static Task<T> ReadRequiredEndpointAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> answer, string baseUrl,
        CancellationToken cancellationToken) =>
        response.StatusCode == HttpStatusCode.NotFound
            ? throw new MusicServerException(MusicServerError.UnsupportedServer, $"{baseUrl} has no Jellyfin API.")
            : ReadAsync(response, answer, baseUrl, cancellationToken);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> answer, string baseUrl,
        CancellationToken cancellationToken)
    {
        EnsureSuccess(response, baseUrl);
        try
        {
            return await response.Content.ReadFromJsonAsync(answer, cancellationToken).ConfigureAwait(false)
                   ?? throw new MusicServerException(MusicServerError.UnsupportedServer, $"{baseUrl} sent an empty answer.");
        }
        catch (JsonException ex)
        {
            throw new MusicServerException(MusicServerError.UnsupportedServer, $"{baseUrl} didn't answer in Jellyfin JSON.", ex);
        }
    }

    private async Task<T> SendCoreAsync<T>(HttpMethod method, string pathAndQuery,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken,
        EntityTagHeaderValue? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(method, _baseUrl + pathAndQuery);
        request.Headers.Authorization = new AuthenticationHeaderValue("MediaBrowser", _authorizationParameters);
        if (ifNoneMatch is not null) request.Headers.IfNoneMatch.Add(ifNoneMatch);
        return await MusicServerHttp.SendAsync(_httpClient, request, _baseUrl, read, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureSuccess(HttpResponseMessage response, string baseUrl)
    {
        if (response.IsSuccessStatusCode) return;
        var error = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => MusicServerError.SignInFailed,
            HttpStatusCode.NotFound => MusicServerError.NotFound,
            var status when MusicServerHttp.IsServerDown(status) => MusicServerError.Unreachable,
            _ => MusicServerError.ServerError
        };
        throw new MusicServerException(error, $"{baseUrl} answered {(int)response.StatusCode}.");
    }

    private static string AuthorizationParameters(JellyfinClientIdentity identity) =>
        $"Client=\"{Quote(identity.Name)}\", Device=\"{Quote(identity.DeviceName)}\", " +
        $"DeviceId=\"{Quote(identity.DeviceId)}\", Version=\"{Quote(identity.Version)}\"";

    // Jellyfin reads the values URL-encoded, which also keeps quotes and commas from ending them early.
    private static string Quote(string value) => Uri.EscapeDataString(value);

    private static bool IsSupported(string? version)
    {
        // Development builds append a suffix, such as 12.1.0-dev.
        var number = version?.Split('-')[0];
        return Version.TryParse(number, out var parsed) && parsed >= MinimumVersion;
    }

    private static ServerSongMetadata ToMetadata(JellyfinItem item)
    {
        var source = item.MediaSources?.FirstOrDefault();
        var audio = source?.MediaStreams?.Find(stream => stream.Type == "Audio");
        var albumCover = item.AlbumId is not null && item.AlbumPrimaryImageTag is not null;
        var coverTag = albumCover ? item.AlbumPrimaryImageTag : item.ImageTags?.GetValueOrDefault("Primary");
        return new ServerSongMetadata
        {
            RemoteId = item.Id,
            // The file's own extension; the container name is vaguer, such as "ogg" for Opus or "asf" for WMA.
            FileExtension = NullIfEmpty(Path.GetExtension(item.Path.AsSpan()).TrimStart('.').ToString()),
            Title = item.Name ?? string.Empty,
            Album = item.Album,
            Artists = item.Artists ?? [],
            AlbumArtists = item.AlbumArtists switch
            {
                null or [] => [],
                [{ Name: { } name }] => [name],
                var artists => artists.Select(artist => artist.Name).OfType<string>().ToList()
            },
            Genres = item.Genres ?? [],
            Duration = TimeSpan.FromTicks(item.RunTimeTicks ?? 0),
            TrackNumber = item.IndexNumber,
            DiscNumber = item.ParentIndexNumber,
            Year = item.ProductionYear,
            Bitrate = source?.Bitrate / 1000,
            SampleRate = audio?.SampleRate,
            Channels = audio?.Channels,
            Composer = item.People switch
            {
                null or [] => null,
                [var person] => person.Type == "Composer" ? NullIfEmpty(person.Name) : null,
                var people => NullIfEmpty(string.Join(", ", people.Where(p => p.Type == "Composer").Select(p => p.Name)))
            },
            // Jellyfin normalizes toward -18 LUFS, the reference ReplayGain 2.0 uses, so its gain carries over unchanged.
            ReplayGainTrackGain = item.NormalizationGain,
            MusicBrainzTrackId = ProviderId(item, "MusicBrainzRecording") ?? ProviderId(item, "MusicBrainzTrack"),
            MusicBrainzReleaseId = ProviderId(item, "MusicBrainzAlbum"),
            MusicBrainzReleaseGroupId = ProviderId(item, "MusicBrainzReleaseGroup"),
            CoverArtId = albumCover ? item.AlbumId : coverTag is not null ? item.Id : null,
            CoverArtTag = coverTag,
            IsFavorite = item.UserData?.IsFavorite ?? false,
            PlayCount = item.UserData?.PlayCount ?? 0,
            LastPlayedUtc = item.UserData?.LastPlayedDate?.UtcDateTime,
            AddedUtc = item.DateCreated?.UtcDateTime
        };
    }

    private static string? ProviderId(JellyfinItem item, string provider) =>
        NullIfEmpty(item.ProviderIds?.GetValueOrDefault(provider));

    private sealed record PublicSystemInfo(string? ServerName, string? Version);

    private sealed record AuthenticateByName(string Username, string Pw);

    private sealed record AuthenticationResult(string AccessToken, JellyfinUser User);

    private sealed record JellyfinUser(string Id);

    private sealed record ItemsResult(List<JellyfinItem>? Items, int? TotalRecordCount, int? StartIndex)
    {
        public List<JellyfinItem> RequireItems(string baseUrl, int start)
        {
            if (Items is null || StartIndex is { } offset && offset != start ||
                Items.Exists(item => string.IsNullOrWhiteSpace(item?.Id)))
                throw IncompleteListing(baseUrl, "Items");
            return Items;
        }
    }

    private sealed record PlaylistItems(List<PlaylistEntry>? Items, int? TotalRecordCount);

    private readonly record struct PlaylistEntry(string Id);

    private sealed record NamedItem(string? Name);

    private sealed record Person(string? Name, string? Type);

    private sealed record MediaSource(int? Bitrate, List<MediaStream>? MediaStreams);

    private sealed record MediaStream(string? Type, int? SampleRate, int? Channels);

    private sealed record LyricsResult(List<JellyfinLyricLine>? Lyrics);

    private sealed record JellyfinLyricLine(string? Text, long? Start);

    private sealed record UserItemData(bool IsFavorite, int PlayCount, DateTimeOffset? LastPlayedDate);

    private sealed class JellyfinItem
    {
        public string Id { get; init; } = string.Empty;
        public string? Name { get; init; }
        public string? Path { get; init; }
        public string? CollectionType { get; init; }
        public string? Album { get; init; }
        public string? AlbumId { get; init; }
        public string? AlbumPrimaryImageTag { get; init; }
        public List<NamedItem>? AlbumArtists { get; init; }
        public List<string>? Artists { get; init; }
        public List<string>? Genres { get; init; }
        public List<Person>? People { get; init; }
        public long? RunTimeTicks { get; init; }
        public int? IndexNumber { get; init; }
        public int? ParentIndexNumber { get; init; }
        public int? ProductionYear { get; init; }
        public double? NormalizationGain { get; init; }
        public DateTimeOffset? DateCreated { get; init; }
        public Dictionary<string, string>? ImageTags { get; init; }
        public Dictionary<string, string>? ProviderIds { get; init; }
        public List<MediaSource>? MediaSources { get; init; }
        public UserItemData? UserData { get; init; }
    }

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(PublicSystemInfo))]
    [JsonSerializable(typeof(AuthenticateByName))]
    [JsonSerializable(typeof(AuthenticationResult))]
    [JsonSerializable(typeof(ItemsResult))]
    [JsonSerializable(typeof(PlaylistItems))]
    [JsonSerializable(typeof(LyricsResult))]
    private sealed partial class JellyfinJson : JsonSerializerContext;
}

internal sealed class JellyfinConnector(IAppInfoService appInfo) : MusicServerConnector
{
    public override bool SupportsApiKey => false;

    public override Task<ServerSignIn> SignInAsync(HttpClient httpClient, MusicServer server, string secret) =>
        JellyfinClient.SignInAsync(httpClient, server, secret, Identity(server));

    public override IMusicServerClient CreateClient(HttpClient httpClient, MusicServer server, string secret) =>
        new JellyfinClient(httpClient, server.BaseUrl, server.UserId!, secret, Identity(server));

    private JellyfinClientIdentity Identity(MusicServer server) =>
        new(appInfo.GetAppName(), appInfo.GetAppVersion(), Environment.MachineName, server.FolderId.ToString("N"));
}

// Jellyfin keeps one sign-in per device ID. Keep that ID stable for the lifetime of the server entry.
internal sealed record JellyfinClientIdentity(string Name, string Version, string DeviceName, string DeviceId);
