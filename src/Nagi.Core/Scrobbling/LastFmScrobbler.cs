using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.Model;
using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

internal sealed class LastFmScrobbler(
    LastFmClient client,
    LastFmAccount account,
    SettingsService settings,
    IDbContextFactory<MusicDbContext> contexts,
    ILogger<LastFmScrobbler> logger) : IListenSubmitter
{
    private const int BatchSize = 50;

    public string Name => "Last.fm";

    public IReadOnlyCollection<Setting> Settings { get; } =
        [ScrobblingSettings.LastFmEnabledSinceUtc, ScrobblingSettings.LastFmNowPlaying];

    public async Task UpdateNowPlayingAsync(Song song)
    {
        if (!settings.Get(ScrobblingSettings.LastFmNowPlaying) || account.Session is not { } session) return;
        var track = new Track(song.PrimaryArtistName, song.Title, song.Album?.Title, song.DurationTicks, song.TrackNumber);
        if (track.Fields(session.Secret) is not { } fields) return;
        await client.SubmitAsync(fields, null, () => settings.Get(ScrobblingSettings.LastFmNowPlaying) && account.Session == session,
            () => account.Expire(session), CancellationToken.None).ConfigureAwait(false);
    }

    public async Task SubmitPendingAsync(CancellationToken cancellationToken)
    {
        if (settings.Get(ScrobblingSettings.LastFmEnabledSinceUtc) is not { } since ||
            account.Session is not { } session) return;

        bool StillEnabled() => settings.Get(ScrobblingSettings.LastFmEnabledSinceUtc) == since && account.Session == session;

        var cutoff = since > session.SinceUtc ? since : session.SinceUtc;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var pending = db.ListenHistory
            .Where(l => l.IsEligibleForScrobbling && !l.IsSubmittedToLastFm && l.ListenTimestampUtc >= cutoff)
            .OrderBy(l => l.ListenTimestampUtc).ThenBy(l => l.Id)
            .Take(BatchSize)
            .Select(l => new PendingListen(l.Id, l.ListenTimestampUtc, new Track(
                l.Song.PrimaryArtistName, l.Song.Title, l.Song.Album == null ? null : l.Song.Album.Title,
                l.Song.DurationTicks, l.Song.TrackNumber)));

        while (true)
        {
            var batch = await pending.ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var listen in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var outcome = SubmissionOutcome.PermanentFailure;
                if (listen.Track.Fields(session.Secret) is { } fields)
                {
                    outcome = await client.SubmitAsync(fields, listen.ListenTimestampUtc, StillEnabled,
                        () => account.Expire(session), cancellationToken).ConfigureAwait(false);
                    if (outcome == SubmissionOutcome.TransientFailure) return;
                }
                if (outcome == SubmissionOutcome.PermanentFailure)
                    logger.LogWarning("Skipping listen {Id} rejected by Last.fm.", listen.Id);

                await db.ListenHistory.Where(l => l.Id == listen.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(l => l.IsSubmittedToLastFm, true), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            if (batch.Count < BatchSize) return;
        }
    }

    private readonly record struct PendingListen(long Id, DateTime ListenTimestampUtc, Track Track);

    private sealed record Track(string Artist, string Title, string? Album, long DurationTicks, int? Number)
    {
        public Dictionary<string, string>? Fields(string key)
        {
            if (string.IsNullOrWhiteSpace(Artist) || string.IsNullOrWhiteSpace(Title)) return null;
            var fields = new Dictionary<string, string> { ["sk"] = key, ["artist"] = Artist, ["track"] = Title };
            if (!string.IsNullOrWhiteSpace(Album)) fields["album"] = Album;
            if (DurationTicks > 0) fields["duration"] = (DurationTicks / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture);
            if (Number is > 0) fields["trackNumber"] = Number.Value.ToString(CultureInfo.InvariantCulture);
            return fields;
        }
    }
}
