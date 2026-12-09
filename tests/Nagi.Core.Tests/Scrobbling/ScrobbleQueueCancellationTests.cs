using Nagi.Core.Model;
using System.Net;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scrobbling;

public class ScrobbleQueueCancellationTests
{
    [Fact]
    public async Task Cancellation_StopsInFlightRequestAndPreservesAcknowledgedListens()
    {
        using var db = new DbContextFactoryTestHelper();
        using var handler = new TestHttpMessageHandler();
        await using var pipeline = TestProviderPipeline.Build(ServiceProviderIds.ListenBrainz);
        using var cancellation = new CancellationTokenSource();
        var credentials = Substitute.For<ICredentialLockerService>();
        credentials.RetrieveCredential("Nagi/ListenBrainz").Returns(("token", "token"));
        var settings = TestSettings.Create();
        var account = TestSettings.ListenBrainzAccount(settings, credentials);
        settings.Set(ScrobblingSettings.ListenBrainzScrobbling, true);
        settings.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, DateTime.UtcNow.AddDays(-1));
        var httpFactory = handler.CreateFactory();

        await using (var context = db.ContextFactory.CreateDbContext())
        {
            var song = new Song
            {
                Title = "Song",
                FilePath = "C:/Music/song.mp3",
                Folder = new Folder { Name = "Music", Path = "C:/Music" }
            };
            song.SongArtists.Add(new SongArtist { Artist = new Artist { Name = "Artist" } });
            song.SyncDenormalizedFields();
            context.Songs.Add(song);
            context.ListenHistory.AddRange(Enumerable.Range(1, 101).Select(id => new ListenHistory
            {
                Id = id,
                Song = song,
                IsEligibleForScrobbling = true,
                ListenTimestampUtc = DateTime.UtcNow.AddMinutes(-102).AddSeconds(id)
            }));
            await context.SaveChangesAsync();
        }

        var submitter = new ListenBrainzScrobblerService(httpFactory, pipeline, db.ContextFactory, settings, account,
            Substitute.For<IAppInfoService>(), NullLogger<ListenBrainzScrobblerService>.Instance);
        const string successBody = "{}";
        handler.RespondSequence((HttpStatusCode.OK, successBody));
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.SendAsyncFunc = async (_, ct) =>
        {
            requestStarted.SetResult();
            await releaseRequest.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(successBody) };
        };

        var processing = submitter.SubmitPendingAsync(cancellation.Token);
        try
        {
            await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing.WaitAsync(TimeSpan.FromSeconds(2)));

            await using var context = db.ContextFactory.CreateDbContext();
            var listens = await context.ListenHistory.AsNoTracking().OrderBy(listen => listen.Id).ToListAsync();
            var submitted = listens.Select(listen => listen.IsSubmittedToListenBrainz).ToArray();
            submitted.Take(100).Should().OnlyContain(value => value);
            submitted.Last().Should().BeFalse();

            handler.Respond(HttpStatusCode.OK, successBody);
            await submitter.SubmitPendingAsync(CancellationToken.None);
            handler.Requests.Should().HaveCount(3);
            (await context.ListenHistory.AsNoTracking().AllAsync(listen => listen.IsSubmittedToListenBrainz))
                .Should().BeTrue();
        }
        finally
        {
            releaseRequest.TrySetResult();
            try { await processing; }
            catch (OperationCanceledException) { }
        }
    }
}
