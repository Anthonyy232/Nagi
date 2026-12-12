using Nagi.Core.Model;
using Nagi.Presentation.Lists;
using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Insights;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Insights;

public class InsightsSeeAllViewModelTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));

    private const int RankedSongs = 60;

    [Fact]
    public async Task Open_ShowsTheFirstPageForTheChosenRangeAndMetric()
    {
        var statistics = new FakeStatistics();
        var viewModel = CreateViewModel(statistics);
        viewModel.SelectedTimeRange = InsightsViewModel.TimeRanges[^1];
        await viewModel.Songs.Sort.ChangeCommand.ExecuteAsync(SortMetric.Duration);

        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);

        statistics.Requests.Last().Should().Be(new SongRequest(null, SortMetric.Duration, 0, 25, ""));
        viewModel.SeeAll.Category.Should().BeSameAs(viewModel.Songs);
        viewModel.SeeAll.CurrentPage.Should().Be(1);
        viewModel.SeeAll.TotalPages.Should().Be(3);
        viewModel.SeeAll.CanPaginate.Should().BeTrue();
        Titles(viewModel).Should().Equal(Enumerable.Range(1, 25).Select(rank => $"Song {rank}"));
    }

    [Fact]
    public async Task NextAndPreviousPage_ShowTheAdjacentPages()
    {
        var viewModel = CreateViewModel(new FakeStatistics());
        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);

        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);
        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);

        viewModel.SeeAll.CurrentPage.Should().Be(3);
        viewModel.SeeAll.NextPageCommand.CanExecute(null).Should().BeFalse();
        Titles(viewModel).Should().Equal(Enumerable.Range(51, 10).Select(rank => $"Song {rank}"));

        await viewModel.SeeAll.PreviousPageCommand.ExecuteAsync(null);

        viewModel.SeeAll.CurrentPage.Should().Be(2);
        Titles(viewModel).Should().Equal(Enumerable.Range(26, 25).Select(rank => $"Song {rank}"));
    }

    [Fact]
    public async Task FailedReopen_ClearsThePreviousRankingAndPagination()
    {
        var statistics = new FakeStatistics();
        var viewModel = CreateViewModel(statistics);
        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);
        statistics.Songs = _ => Task.FromException<StatisticsPage<SongStats>>(new IOException("Page unavailable"));

        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);

        viewModel.SeeAll.Items.Should().BeEmpty();
        viewModel.SeeAll.CurrentPage.Should().Be(1);
        viewModel.SeeAll.CanPaginate.Should().BeFalse();
    }

    [Fact]
    public async Task FailedNextPage_KeepsTheShownPageAndAllowsRetry()
    {
        var statistics = new FakeStatistics();
        var viewModel = CreateViewModel(statistics);
        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        statistics.Songs = _ => Task.FromException<StatisticsPage<SongStats>>(new IOException("Page unavailable"));

        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);

        viewModel.SeeAll.CurrentPage.Should().Be(1);
        viewModel.SeeAll.IsLoading.Should().BeFalse();
        Titles(viewModel).Should().HaveCount(25).And.StartWith("Song 1");

        statistics.Songs = request => Task.FromResult(FakeStatistics.Rank(request));
        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);

        viewModel.SeeAll.CurrentPage.Should().Be(2);
        Titles(viewModel).Should().HaveCount(25).And.StartWith("Song 26");
    }

    [Fact]
    public async Task Search_ReturnsToTheFirstPageAndFilters()
    {
        var statistics = new FakeStatistics();
        var viewModel = CreateViewModel(statistics);
        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);

        viewModel.SeeAll.SearchTerm = "Song 5";
        await viewModel.SeeAll.SearchCommand.ExecuteAsync(null);

        statistics.Requests.Last().Should().Be(new SongRequest(_time.GetUtcNow().UtcDateTime.AddDays(-30), SortMetric.PlayCount, 0, 25, "Song 5"));
        viewModel.SeeAll.CurrentPage.Should().Be(1);
        viewModel.SeeAll.TotalPages.Should().Be(1);
        Titles(viewModel).Should().Equal(new[] { 5 }.Concat(Enumerable.Range(50, 10)).Select(rank => $"Song {rank}"));
    }

    [Fact]
    public async Task ChangingThePageSize_ReloadsFromTheFirstPage()
    {
        var statistics = new FakeStatistics();
        var settings = TestSettings.Create();
        settings.Set(ListSettings.SongsPerPage, 25);
        var viewModel = CreateViewModel(statistics, settings);
        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        await viewModel.SeeAll.NextPageCommand.ExecuteAsync(null);

        settings.Set(ListSettings.SongsPerPage, 50);
        await WaitUntilAsync(viewModel.SeeAll, () => !viewModel.SeeAll.IsLoading && viewModel.SeeAll.Items.Count == 50);

        statistics.Requests.Last().Limit.Should().Be(50);
        viewModel.SeeAll.PageSize.Selected!.Value.Should().Be(50);
        viewModel.SeeAll.CurrentPage.Should().Be(1);
        viewModel.SeeAll.TotalPages.Should().Be(2);
        Titles(viewModel).Should().StartWith("Song 1");
    }

    [Fact]
    public async Task Close_ClearsTheCategoryAndSearch()
    {
        var viewModel = CreateViewModel(new FakeStatistics());
        await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        viewModel.SeeAll.SearchTerm = "Song 5";
        await viewModel.SeeAll.SearchCommand.ExecuteAsync(null);

        viewModel.SeeAll.CloseCommand.Execute(null);

        viewModel.SeeAll.IsOpen.Should().BeFalse();
        viewModel.SeeAll.Category.Should().BeNull();
        viewModel.SeeAll.SearchTerm.Should().BeEmpty();
    }

    [Fact]
    public async Task Close_IgnoresALateResponse()
    {
        var statistics = new FakeStatistics();
        var response = new TaskCompletionSource<StatisticsPage<SongStats>>(TaskCreationOptions.RunContinuationsAsynchronously);
        statistics.Songs = _ => response.Task;
        var viewModel = CreateViewModel(statistics);

        var load = viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        viewModel.SeeAll.CloseCommand.Execute(null);
        response.SetResult(new StatisticsPage<SongStats>([Stats("Stale song", 1)], 200));
        await load;

        viewModel.SeeAll.IsOpen.Should().BeFalse();
        viewModel.SeeAll.IsLoading.Should().BeFalse();
        viewModel.SeeAll.TotalPages.Should().Be(1);
        viewModel.SeeAll.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchingCategory_ASlowEarlierLoadDoesNotOverwriteTheNewerOne(bool earlierLoadFails)
    {
        var statistics = new FakeStatistics();
        var songs = new TaskCompletionSource<StatisticsPage<SongStats>>(TaskCreationOptions.RunContinuationsAsynchronously);
        statistics.Songs = _ => songs.Task;
        var viewModel = CreateViewModel(statistics);

        var earlierLoad = viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
        var newerLoad = viewModel.Artists.OpenSeeAllCommand.ExecuteAsync(null);
        if (earlierLoadFails) songs.SetException(new IOException("Earlier request failed"));
        else songs.SetResult(new StatisticsPage<SongStats>([Stats("Stale song", 1)], 200));
        await Task.WhenAll(earlierLoad, newerLoad);
        await WaitUntilAsync(viewModel.SeeAll, () => !viewModel.SeeAll.IsLoading && viewModel.SeeAll.Items.Count > 0);

        viewModel.SeeAll.Category.Should().BeSameAs(viewModel.Artists);
        viewModel.SeeAll.TotalPages.Should().Be(1);
        viewModel.SeeAll.Items.Should().ContainSingle().Which.Should().BeOfType<TopArtistItem>()
            .Which.Name.Should().Be("Artist");
    }

    private static IEnumerable<string> Titles(InsightsViewModel viewModel) =>
        viewModel.SeeAll.Items.Cast<TopSongItem>().Select(item => item.Title);

    private static SongStats Stats(string title, int rank) => new(new Song { Title = title }, 1, TimeSpan.Zero, rank);

    private static Task WaitUntilAsync(InsightsSeeAllViewModel viewModel, Func<bool> condition)
    {
        var met = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, _) =>
        {
            if (condition()) met.TrySetResult();
        };
        if (condition()) met.TrySetResult();
        return met.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private InsightsViewModel CreateViewModel(FakeStatistics statistics, SettingsService? settings = null)
    {
        if (settings is null)
        {
            settings = TestSettings.Create();
            settings.Set(ListSettings.SongsPerPage, 25);
        }

        return new InsightsViewModel(statistics.Service,
            Substitute.For<ILibraryNotifier>(), new ImmediateDispatcher(), Substitute.For<IMusicNavigationService>(),
            Substitute.For<IListeningService>(), Substitute.For<IUIService>(), settings,
            NullLogger<InsightsViewModel>.Instance, _time);
    }

    private sealed record SongRequest(DateTime? Start, SortMetric Metric, int Offset, int Limit, string? SearchTerm);

    private sealed class FakeStatistics
    {
        private readonly ConcurrentQueue<SongRequest> _requests = new();

        public FakeStatistics()
        {
            Service.GetTopSongsAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(), Arg.Any<int>(),
                    Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var request = new SongRequest(call.ArgAt<TimeRange>(0).StartUtc, call.ArgAt<SortMetric>(1),
                        call.ArgAt<int>(2), call.ArgAt<int>(3), call.ArgAt<string?>(4));
                    _requests.Enqueue(request);
                    return Songs(request);
                });
            Service.GetTopArtistsAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(), Arg.Any<int>(),
                    Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(new StatisticsPage<ArtistStats>([new(new Artist { Name = "Artist" }, 1, TimeSpan.Zero, 1)], 1));
            Service.GetTopAlbumsAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(), Arg.Any<int>(),
                    Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(new StatisticsPage<AlbumStats>([], 0));
            Service.GetTopGenresAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(), Arg.Any<int>(),
                    Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(new StatisticsPage<GenreStats>([], 0));
            Service.GetListeningPatternsAsync(Arg.Any<TimeRange>(), Arg.Any<CancellationToken>())
                .Returns(new ListeningPatternStats(DayOfWeek.Monday, 12));
        }

        public IStatisticsService Service { get; } = Substitute.For<IStatisticsService>();

        public IReadOnlyCollection<SongRequest> Requests => _requests;

        public Func<SongRequest, Task<StatisticsPage<SongStats>>> Songs { get; set; } =
            request => Task.FromResult(Rank(request));

        public static StatisticsPage<SongStats> Rank(SongRequest request)
        {
            var matches = Enumerable.Range(1, RankedSongs)
                .Select(rank => Stats($"Song {rank}", rank))
                .Where(stats => string.IsNullOrEmpty(request.SearchTerm) || stats.Song.Title.Contains(request.SearchTerm))
                .ToList();
            return new StatisticsPage<SongStats>(
                matches.Skip(request.Offset).Take(request.Limit).ToList(), matches.Count);
        }
    }
}
