using System.Collections.Specialized;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Presentation.Common;
using Nagi.Presentation.Player;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Player;

public class RecentHistoryViewModelTests
{
    private static readonly DateTime Today = new(2026, 6, 15);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));

    public RecentHistoryViewModelTests() =>
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2"));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PlaybackRefresh_PrependsNewListensWithoutResettingRowsOrLosingLoadedPages(int daysLater)
    {
        var library = Substitute.For<ILibraryReader>();
        var listening = Substitute.For<IListeningService>();
        var today = _time.GetUtcNow().UtcDateTime;
        var listens = Enumerable.Range(0, 102)
            .Select(index => new RecentListen(index, Guid.NewGuid(), $"Song {index}", "Artist", today.AddMinutes(-index)))
            .ToArray();
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns(listens.Take(100).ToArray());
        listening.GetRecentListensAsync("", 100, 100, Arg.Any<CancellationToken>()).Returns(listens.Skip(100).ToArray());
        using var viewModel = new RecentHistoryViewModel(library, listening, new ImmediateDispatcher(), NullLogger.Instance, _time);
        viewModel.SetActive(true);
        await viewModel.SearchAsync();
        await ((IIncrementalItemSource)viewModel.Entries).LoadMoreItemsAsync();
        var originalTracks = viewModel.Entries.OfType<RecentListenEntry>().ToArray();
        var changes = new List<NotifyCollectionChangedAction>();
        viewModel.Entries.CollectionChanged += (_, args) => changes.Add(args.Action);
        _time.Advance(daysLater == 0 ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(12));
        var latest = new RecentListen(102, listens[0].SongId, "Played again", "Artist", _time.GetUtcNow().UtcDateTime);
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>())
            .Returns(new[] { latest }.Concat(listens.Take(99)).ToArray());

        await viewModel.RefreshAsync();

        var tracks = viewModel.Entries.OfType<RecentListenEntry>().ToArray();
        tracks[0].Listen.Should().Be(latest);
        tracks.Skip(1).Should().Equal(originalTracks, (actual, original) => ReferenceEquals(actual, original));
        viewModel.Entries.OfType<RecentListenDateHeader>().Select(header => header.Date)
            .Should().Equal(daysLater == 0 ? [Today] : new[] { Today.AddDays(1), Today });
        viewModel.Entries.OfType<RecentListenDateHeader>().Select(header => header.Title)
            .Should().Equal(daysLater == 0
                ? [Strings.Listening_Today]
                : new[] { Strings.Listening_Today, Strings.Listening_Yesterday });
        changes.Should().NotContain(NotifyCollectionChangedAction.Reset);
        viewModel.HasMore.Should().BeFalse();
        changes.Clear();

        await viewModel.RefreshAsync();

        changes.Should().BeEmpty();

        _time.Advance(TimeSpan.FromDays(1));
        await viewModel.RefreshAsync();

        viewModel.Entries.OfType<RecentListenDateHeader>().Select(header => header.Title)
            .Should().Equal(daysLater == 0
                ? [Strings.Listening_Yesterday]
                : new[] { Strings.Listening_Yesterday, Today.ToString("D") });
        changes.Should().OnlyContain(action => action == NotifyCollectionChangedAction.Replace);
    }

    [Fact]
    public async Task PlaybackRefreshDuringPaging_KeepsThePageAndPrependsTheNewListen()
    {
        var listening = Substitute.For<IListeningService>();
        var now = _time.GetUtcNow().UtcDateTime;
        var first = Enumerable.Range(1, 100)
            .Select(i => new RecentListen(i, Guid.NewGuid(), $"Song {i}", "Artist", now.AddMinutes(-i))).ToArray();
        var older = new RecentListen(101, Guid.NewGuid(), "Older", "Artist", now.AddMinutes(-101));
        var latest = new RecentListen(102, Guid.NewGuid(), "Latest", "Artist", now);
        var page = new TaskCompletionSource<IReadOnlyList<RecentListen>>(TaskCreationOptions.RunContinuationsAsynchronously);
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns(first);
        listening.GetRecentListensAsync("", 100, 100, Arg.Any<CancellationToken>()).Returns(page.Task);
        using var history = new RecentHistoryViewModel(Substitute.For<ILibraryReader>(), listening, new ImmediateDispatcher(), NullLogger.Instance, _time);
        history.SetActive(true);
        await history.SearchAsync();
        var loading = ((IIncrementalItemSource)history.Entries).LoadMoreItemsAsync();
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns([latest, .. first.Take(99)]);

        var refresh = history.RefreshAsync();
        page.SetResult([older]);
        await Task.WhenAll(loading, refresh);

        history.Entries.OfType<RecentListenEntry>().Select(row => row.Listen).Should().Equal(first.Prepend(latest).Append(older));
    }

    [Fact]
    public async Task DisposalDuringSearch_IgnoresLateResultsAndLoadingNotifications()
    {
        var listening = Substitute.For<IListeningService>();
        var pending = new TaskCompletionSource<IReadOnlyList<RecentListen>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            entered.TrySetResult();
            return pending.Task;
        });
        var dispatcher = new QueuedDispatcher();
        using var history = new RecentHistoryViewModel(Substitute.For<ILibraryReader>(), listening, dispatcher, NullLogger.Instance, _time);
        history.SetActive(true);
        var search = await dispatcher.NextAsync();
        var loading = search();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        history.Dispose();
        var changes = new List<string?>();
        history.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        pending.SetResult([new RecentListen(1, Guid.NewGuid(), "Late", "Artist", _time.GetUtcNow().UtcDateTime)]);
        await loading;

        changes.Should().BeEmpty();
        history.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchDuringIncrementalLoad_DoesNotBlockNewPagesOrAppendOldResults()
    {
        RecentListen[] FullPage(string title) => Enumerable.Range(0, 100)
            .Select(index => new RecentListen(index, Guid.NewGuid(), title, "Artist", _time.GetUtcNow().UtcDateTime)).ToArray();
        var library = Substitute.For<ILibraryReader>();
        var listening = Substitute.For<IListeningService>();
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns(FullPage("Original"));
        listening.GetRecentListensAsync("New", 0, 100, Arg.Any<CancellationToken>()).Returns(FullPage("New"));
        listening.GetRecentListensAsync("New", 100, 100, Arg.Any<CancellationToken>())
            .Returns([new RecentListen(100, Guid.NewGuid(), "New page", "Artist", _time.GetUtcNow().UtcDateTime)]);
        var oldPage = new TaskCompletionSource<IReadOnlyList<RecentListen>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listening.GetRecentListensAsync("", 100, 100, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            entered.TrySetResult();
            return oldPage.Task;
        });
        using var viewModel = new RecentHistoryViewModel(library, listening, new ImmediateDispatcher(), NullLogger.Instance, _time);
        viewModel.SetActive(true);
        await viewModel.SearchAsync();
        var entries = (IIncrementalItemSource)viewModel.Entries;
        var pending = entries.LoadMoreItemsAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.SearchTerm = "New";
        await viewModel.SearchAsync();
        (await entries.LoadMoreItemsAsync().WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(1);
        oldPage.SetResult([new RecentListen(101, Guid.NewGuid(), "Stale", "Artist", _time.GetUtcNow().UtcDateTime)]);

        (await pending).Should().Be(0);
        viewModel.Entries.OfType<RecentListenEntry>().Should().HaveCount(101).And.OnlyContain(entry => entry.Title.StartsWith("New"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IncrementalHistory_CoalescesRequestsAndPreservesDateGroupsAcrossPages(int daysLater)
    {
        var library = Substitute.For<ILibraryReader>();
        var listening = Substitute.For<IListeningService>();
        var today = _time.GetUtcNow().UtcDateTime;
        var firstPage = Enumerable.Range(0, 100)
            .Select(index => new RecentListen(index, Guid.NewGuid(), $"Song {index}", "Artist", today.AddMinutes(-index)))
            .ToArray();
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns(firstPage);
        var nextPage = new TaskCompletionSource<IReadOnlyList<RecentListen>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listening.GetRecentListensAsync("", 100, 100, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            entered.TrySetResult();
            return nextPage.Task;
        });
        using var viewModel = new RecentHistoryViewModel(library, listening, new ImmediateDispatcher(), NullLogger.Instance, _time);
        viewModel.SetActive(true);
        await viewModel.SearchAsync();
        var entries = (IIncrementalItemSource)viewModel.Entries;
        var firstLoad = entries.LoadMoreItemsAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var duplicateLoad = entries.LoadMoreItemsAsync();
        _time.Advance(TimeSpan.FromDays(daysLater));
        nextPage.SetResult([
            new RecentListen(100, Guid.NewGuid(), "Earlier today", "Artist", today.AddHours(-2)),
            new RecentListen(101, Guid.NewGuid(), "Yesterday", "Artist", today.AddDays(-1))
        ]);
        (await firstLoad).Should().Be(3);
        (await duplicateLoad).Should().Be(3);

        viewModel.Entries.OfType<RecentListenEntry>().Should().HaveCount(102);
        viewModel.Entries.OfType<RecentListenDateHeader>().Select(header => header.Title)
            .Should().Equal(daysLater == 0
                ? [Strings.Listening_Today, Strings.Listening_Yesterday]
                : new[] { Strings.Listening_Yesterday, Today.AddDays(-1).ToString("D") });
        entries.HasMoreItems.Should().BeFalse();
        await listening.Received(1).GetRecentListensAsync("", 100, 100, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchSupersedesPendingLoadAndHistoryLoadsOnlyWhileVisible()
    {
        var library = Substitute.For<ILibraryReader>();
        var listening = Substitute.For<IListeningService>();
        var old = new TaskCompletionSource<IReadOnlyList<RecentListen>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var latest = new RecentListen(2, Guid.NewGuid(), "Found", "Artist", _time.GetUtcNow().UtcDateTime);
        listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns(_ => { oldEntered.TrySetResult(); return old.Task; });
        listening.GetRecentListensAsync("Found", 0, 100, Arg.Any<CancellationToken>()).Returns(new[] { latest });
        var dispatcher = new QueuedDispatcher { Hold = false };
        using var viewModel = new RecentHistoryViewModel(library, listening, dispatcher, NullLogger.Instance, _time);
        await viewModel.SearchAsync();
        await listening.DidNotReceive().GetRecentListensAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());

        dispatcher.Hold = true;
        viewModel.SetActive(true);
        var initialSearch = await dispatcher.NextAsync();
        dispatcher.Hold = false;
        var initialLoad = initialSearch();
        await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.SearchTerm = "Found";
        await viewModel.SearchAsync();
        old.SetResult([new RecentListen(1, Guid.NewGuid(), "Stale", "Artist", _time.GetUtcNow().UtcDateTime)]);
        await initialLoad.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.SetActive(false);

        viewModel.Entries.OfType<RecentListenEntry>().Should().ContainSingle().Which.Listen.Should().Be(latest);
        await viewModel.SearchAsync();
        await listening.Received(1).GetRecentListensAsync("Found", 0, 100, Arg.Any<CancellationToken>());
    }
}
