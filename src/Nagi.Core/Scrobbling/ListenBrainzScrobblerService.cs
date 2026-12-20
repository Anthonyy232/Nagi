using Nagi.Core.Model;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public partial class ListenBrainzScrobblerService : IListenBrainzScrobblerService, IListenSubmitter
{
    private const string DefaultBaseUrl = "https://api.listenbrainz.org";
    private const string SubmitListensPath = "/1/submit-listens";
    private const string ValidateTokenPath = "/1/validate-token";
    private const int BatchSize = 100;
    private const int RetryBatchSize = 10;

    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly HttpClient _httpClient;
    private readonly ProviderPipelineProvider _pipelines;
    private readonly ILogger<ListenBrainzScrobblerService> _logger;
    private readonly SettingsService _settingsService;
    private readonly IListenBrainzAccount _account;
    private readonly IAppInfoService _appInfoService;

    public ListenBrainzScrobblerService(
        IHttpClientFactory httpClientFactory,
        ProviderPipelineProvider pipelines,
        IDbContextFactory<MusicDbContext> contextFactory,
        SettingsService settingsService,
        IListenBrainzAccount account,
        IAppInfoService appInfoService,
        ILogger<ListenBrainzScrobblerService> logger)
    {
        _httpClient = httpClientFactory.CreateClient();
        _pipelines = pipelines;
        _contextFactory = contextFactory;
        _settingsService = settingsService;
        _account = account;
        _appInfoService = appInfoService;
        _logger = logger;
    }

    public string Name => "ListenBrainz";

    public IReadOnlyCollection<Setting> Settings { get; } =
    [
        ScrobblingSettings.ListenBrainzScrobbling, ScrobblingSettings.ListenBrainzNowPlaying, ScrobblingSettings.ListenBrainzServerUrl,
        ScrobblingSettings.ListenBrainzEnabledSinceUtc
    ];

    public async Task UpdateNowPlayingAsync(Song song)
    {
        if (!_settingsService.Get(ScrobblingSettings.ListenBrainzNowPlaying)) return;
        try
        {
            var listen = CreateListen(song.PrimaryArtistName, song.Title, song.Album?.Title, song.DurationTicks,
                song.TrackNumber, song.MusicBrainzTrackId, song.MusicBrainzReleaseId, song.MusicBrainzReleaseGroupId, null);
            if (listen is not null)
                await PostPayloadAsync(new ListenBrainzSubmitPayload { ListenType = "playing_now", Payload = [listen] },
                    CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update ListenBrainz 'Now Playing' for track {TrackTitle}.", song.Title);
        }
    }

    public async Task SubmitPendingAsync(CancellationToken cancellationToken)
    {
        if (!_settingsService.Get(ScrobblingSettings.ListenBrainzScrobbling) ||
            _settingsService.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc) is not { } enabledSince) return;

        if (string.IsNullOrEmpty(_account.Token)) return;
        await using var ctx = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var pending = ctx.ListenHistory
            .Where(lh => lh.IsEligibleForScrobbling
                         && !lh.IsSubmittedToListenBrainz
                         && lh.ListenTimestampUtc >= enabledSince)
            .OrderBy(lh => lh.ListenTimestampUtc).ThenBy(lh => lh.Id)
            .Take(BatchSize)
            .Select(lh => new PendingListen(lh.Id, CreateListen(
                lh.Song.PrimaryArtistName, lh.Song.Title, lh.Song.Album == null ? null : lh.Song.Album.Title,
                lh.Song.DurationTicks, lh.Song.TrackNumber, lh.Song.MusicBrainzTrackId, lh.Song.MusicBrainzReleaseId,
                lh.Song.MusicBrainzReleaseGroupId, lh.ListenTimestampUtc)));

        while (true)
        {
            var batch = await pending.ToListAsync(cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0) return;
            var result = await SubmitAndAcknowledgeAsync(ctx, batch, enabledSince, cancellationToken).ConfigureAwait(false);
            if (result == SubmissionOutcome.TransientFailure || batch.Count < BatchSize) return;
        }
    }

    private readonly record struct PendingListen(long Id, ListenBrainzListen? Listen);

    private async Task<SubmissionOutcome> SubmitAndAcknowledgeAsync(MusicDbContext context, List<PendingListen> entries,
        DateTime enabledSince, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_settingsService.Get(ScrobblingSettings.ListenBrainzScrobbling) ||
            _settingsService.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc) != enabledSince)
            return SubmissionOutcome.TransientFailure;

        var outcome = await SubmitBatchAsync(entries, cancellationToken).ConfigureAwait(false);
        if (outcome == SubmissionOutcome.TransientFailure) return outcome;
        if (outcome == SubmissionOutcome.PermanentFailure && entries.Count > 1)
        {
            var rejectedGroups = 0;
            for (var start = 0; start < entries.Count;)
            {
                var grouped = entries.Count > RetryBatchSize && rejectedGroups < 2;
                var size = grouped ? Math.Min(RetryBatchSize, entries.Count - start) : 1;
                var group = entries.GetRange(start, size);
                var result = await SubmitAndAcknowledgeAsync(context, group, enabledSince, cancellationToken).ConfigureAwait(false);
                if (result == SubmissionOutcome.TransientFailure) return result;
                if (result == SubmissionOutcome.PermanentFailure) rejectedGroups++;
                start += size;
            }
            return rejectedGroups == 0 ? SubmissionOutcome.Success : SubmissionOutcome.PermanentFailure;
        }

        if (outcome == SubmissionOutcome.PermanentFailure)
            _logger.LogWarning("ListenBrainz permanently rejected listen {Id}; dropping it from the queue.", entries[0].Id);
        var ids = entries.Select(entry => entry.Id).ToArray();
        await context.ListenHistory.Where(lh => ids.Contains(lh.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(lh => lh.IsSubmittedToListenBrainz, true),
                CancellationToken.None).ConfigureAwait(false);
        return outcome;
    }

    public async Task<ValidateTokenResult> ValidateTokenAsync(string token, string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new ValidateTokenResult(false, null, Resources.Strings.ListenBrainz_EmptyToken);

        string baseUrl;
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            baseUrl = DefaultBaseUrl;
        }
        else
        {
            var sanitized = SanitizeBaseUrl(serverUrl);
            if (sanitized is null)
                return new ValidateTokenResult(false, null, Resources.Strings.ListenBrainz_InvalidServerUrl);
            baseUrl = sanitized;
        }
        var url = $"{baseUrl}{ValidateTokenPath}";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);

            using var response = await _httpClient.SendAsync(request).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return new ValidateTokenResult(false, null, Resources.Strings.ListenBrainz_InvalidToken);

            if (!response.IsSuccessStatusCode)
                return new ValidateTokenResult(false, null, string.Format(Resources.Strings.ListenBrainz_ServerError, (int)response.StatusCode));

            var parsed = await response.Content.ReadFromJsonAsync(ListenBrainzJson.Default.ListenBrainzValidateTokenResponse)
                .ConfigureAwait(false);

            if (parsed is null)
                return new ValidateTokenResult(false, null, Resources.Strings.ListenBrainz_InvalidResponse);

            return parsed.Valid
                ? new ValidateTokenResult(true, parsed.UserName, null)
                : new ValidateTokenResult(false, null, parsed.Message ?? Resources.Strings.ListenBrainz_InvalidToken);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse ListenBrainz validate-token response.");
            return new ValidateTokenResult(false, null, Resources.Strings.ListenBrainz_InvalidResponse);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ListenBrainz token validation failed.");
            return new ValidateTokenResult(false, null, Resources.Strings.ListenBrainz_Unreachable);
        }
    }

    private Task<SubmissionOutcome> SubmitBatchAsync(IReadOnlyList<PendingListen> entries, CancellationToken cancellationToken)
    {
        var listens = entries.Select(entry => entry.Listen).OfType<ListenBrainzListen>().ToList();
        return listens.Count == 0
            ? Task.FromResult(SubmissionOutcome.Success)
            : PostPayloadAsync(new ListenBrainzSubmitPayload
            {
                ListenType = listens.Count == 1 ? "single" : "import",
                Payload = listens
            }, cancellationToken);
    }

    private static ListenBrainzListen? CreateListen(string artist, string title, string? album, long durationTicks,
        int? trackNumber, string? recordingId, string? releaseId, string? releaseGroupId, DateTime? playedAt)
    {
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title)) return null;

        var listen = new ListenBrainzListen
        {
            ListenedAt = playedAt.HasValue ? new DateTimeOffset(playedAt.Value).ToUnixTimeSeconds() : null
        };
        var metadata = listen.TrackMetadata;
        metadata.ArtistName = artist;
        metadata.TrackName = title;
        metadata.ReleaseName = album;
        var info = metadata.AdditionalInfo;
        info.RecordingMbid = recordingId;
        info.ReleaseMbid = releaseId;
        info.ReleaseGroupMbid = releaseGroupId;
        info.TrackNumber = trackNumber;
        info.DurationMs = durationTicks > 0 ? durationTicks / TimeSpan.TicksPerMillisecond : null;
        return listen;
    }

    private async Task<SubmissionOutcome> PostPayloadAsync(
        ListenBrainzSubmitPayload payload, CancellationToken cancellationToken)
    {
        var token = _account.Token;
        if (string.IsNullOrEmpty(token)) return SubmissionOutcome.TransientFailure;

        var baseUrl = ResolveBaseUrl();
        var url = $"{baseUrl}{SubmitListensPath}";
        var appName = _appInfoService.GetAppName();
        var version = _appInfoService.GetAppVersion();
        foreach (var listen in payload.Payload)
        {
            var info = listen.TrackMetadata.AdditionalInfo;
            info.MediaPlayer = appName;
            info.SubmissionClient = appName;
            info.SubmissionClientVersion = version;
        }

        return await _pipelines.ExecuteWithFallbackAsync(
            ProviderCatalog.ListenBrainz.ProviderId,
            async ct =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                request.Content = JsonContent.Create(payload, ListenBrainzJson.Default.ListenBrainzSubmitPayload);
                _logger.LogDebug("Calling ListenBrainz '{ListenType}' with {Count} listen(s).",
                    payload.ListenType, payload.Payload.Count);
                return await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            },
            async (response, ct) =>
            {
                if (response.IsSuccessStatusCode)
                    return SubmissionOutcome.Success;

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _logger.LogWarning(
                    "ListenBrainz '{ListenType}' failed. Status: {StatusCode}, Response: {ResponseContent}.",
                    payload.ListenType, response.StatusCode, body);

                return response.StatusCode == HttpStatusCode.BadRequest ||
                       response.StatusCode == HttpStatusCode.RequestEntityTooLarge && payload.Payload.Count > 1
                    ? SubmissionOutcome.PermanentFailure
                    : SubmissionOutcome.TransientFailure;
            },
            fallback: SubmissionOutcome.TransientFailure,
            _logger,
            $"submit '{payload.ListenType}'",
            cancellationToken).ConfigureAwait(false);
    }

    private string ResolveBaseUrl()
    {
        var configured = _settingsService.Get(ScrobblingSettings.ListenBrainzServerUrl);
        var sanitized = SanitizeBaseUrl(configured);
        if (sanitized is not null) return sanitized;

        if (!string.IsNullOrWhiteSpace(configured))
            _logger.LogWarning(
                "Configured ListenBrainz server URL is not a valid http(s) URL; falling back to default.");
        return DefaultBaseUrl;
    }

    private static string? SanitizeBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps &&
            !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            return null;
        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
    }

    [JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(ListenBrainzSubmitPayload))]
    [JsonSerializable(typeof(ListenBrainzValidateTokenResponse))]
    internal sealed partial class ListenBrainzJson : JsonSerializerContext;
}
