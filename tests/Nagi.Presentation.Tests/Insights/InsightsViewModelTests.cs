using AwesomeAssertions;
using Nagi.Core.Model;
using Nagi.Presentation.Lists;
using System.Globalization;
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

public class InsightsViewModelTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData("ru-RU", 1, "Воспроизведений: 1")]
    [InlineData("es-ES", 2, "Reproducciones: 2")]
    public async Task LocalizedPlayCounts_LoadInDashboardAndOverlay(string culture, int count, string expected)
    {
        var originalCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var statistics = Substitute.For<IStatisticsService>();
            SongStats[] songs = [new(new Song { Title = "Song" }, count, TimeSpan.FromMinutes(2), 1)];
            ArtistStats[] artists = [new(new Artist { Name = "Artist" }, count, TimeSpan.FromMinutes(2), 1)];
            AlbumStats[] albums = [new(new Album { Title = "Album" }, count, TimeSpan.FromMinutes(2), 1)];
            GenreStats[] genres = [new(new Genre { Name = "Genre" }, count, TimeSpan.FromMinutes(2), 1)];
            StubRankings(statistics, new StatisticsOverview(TimeSpan.FromMinutes(2), new(DayOfWeek.Monday, 12), [],
                new(songs, 1), new(artists, 1), new(albums, 1), new(genres, 1)));
            var viewModel = CreateViewModel(statistics);
            await viewModel.Artists.Sort.ChangeCommand.ExecuteAsync(SortMetric.PlayCount);

            await viewModel.LoadInsightsAsync();

            viewModel.HasData.Should().BeTrue();
            viewModel.Songs.TopItems.Should().ContainSingle().Which.StatText.Should().Be(expected);
            viewModel.Artists.TopItems.Should().ContainSingle().Which.StatText.Should().Be(expected);
            viewModel.Albums.TopItems.Should().ContainSingle().Which.StatText.Should().Be(expected);
            viewModel.Genres.TopItems.Should().ContainSingle().Which.StatText.Should().Be(expected);

            await viewModel.Songs.OpenSeeAllCommand.ExecuteAsync(null);
            viewModel.SeeAll.Items.Should().ContainSingle().Which.StatText.Should().Be(expected);
            await viewModel.Artists.OpenSeeAllCommand.ExecuteAsync(null);
            viewModel.SeeAll.Items.Should().ContainSingle().Which.StatText.Should().Be(expected);
            await viewModel.Albums.OpenSeeAllCommand.ExecuteAsync(null);
            viewModel.SeeAll.Items.Should().ContainSingle().Which.StatText.Should().Be(expected);
            await viewModel.Genres.OpenSeeAllCommand.ExecuteAsync(null);
            viewModel.SeeAll.Items.Should().ContainSingle().Which.StatText.Should().Be(expected);
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DashboardReload_OldCompletionDoesNotOverwriteCurrentState(bool oldFailureArrivesLast)
    {
        var statistics = Substitute.For<IStatisticsService>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldResponse = new TaskCompletionSource<StatisticsOverview>(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentResponse = new TaskCompletionSource<StatisticsOverview>(TaskCreationOptions.RunContinuationsAsynchronously);
        statistics.GetOverviewAsync(Arg.Any<TimeRange>(), Arg.Any<RankingMetrics>(), 10, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                firstStarted.SetResult();
                return oldResponse.Task;
            }, _ => currentResponse.Task);
        var viewModel = CreateViewModel(statistics);
        var oldLoad = viewModel.LoadInsightsAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var currentLoad = viewModel.LoadInsightsAsync();
        try
        {
            if (oldFailureArrivesLast)
            {
                currentResponse.SetResult(Overview(TimeSpan.FromMinutes(3)));
                await currentLoad;
                viewModel.HasData.Should().BeTrue();
                oldResponse.SetException(new IOException("Old request failed"));
                await oldLoad;
                viewModel.HasData.Should().BeTrue();
            }
            else
            {
                oldResponse.SetResult(Overview(TimeSpan.FromMinutes(1)));
                await oldLoad;
                viewModel.IsLoading.Should().BeTrue();
            }
        }
        finally
        {
            oldResponse.TrySetResult(Overview(TimeSpan.Zero));
            currentResponse.TrySetResult(Overview(TimeSpan.FromMinutes(3)));
            await Task.WhenAll(oldLoad, currentLoad);
        }
        viewModel.IsLoading.Should().BeFalse();
        viewModel.HasData.Should().BeTrue();
    }

    [Fact]
    public async Task Dispose_CancelsTheLoadInFlight()
    {
        var statistics = Substitute.For<IStatisticsService>();
        var response = new TaskCompletionSource<StatisticsOverview>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        statistics.GetOverviewAsync(Arg.Any<TimeRange>(), Arg.Any<RankingMetrics>(), 10, Arg.Do<CancellationToken>(ct => started.SetResult(ct)))
            .Returns(response.Task);
        var viewModel = CreateViewModel(statistics);
        var load = viewModel.LoadInsightsAsync();
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.Dispose();

        token.IsCancellationRequested.Should().BeTrue();
        response.SetResult(Overview(TimeSpan.FromMinutes(1)));
        await load;
        viewModel.HasData.Should().BeFalse();
    }

    [Fact]
    public async Task ChangingTheOpenCategorysMetric_ReloadsOverlayAndCard()
    {
        var statistics = Substitute.For<IStatisticsService>();
        StubRankings(statistics, Overview(TimeSpan.Zero, 0));
        var viewModel = CreateViewModel(statistics);
        await viewModel.Albums.OpenSeeAllCommand.ExecuteAsync(null);
        statistics.ClearReceivedCalls();

        await viewModel.Albums.Sort.ChangeCommand.ExecuteAsync(SortMetric.Duration);

        await statistics.Received(1).GetTopAlbumsAsync(Arg.Any<TimeRange>(), SortMetric.Duration, 0, 25,
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await statistics.Received(1).GetTopAlbumsAsync(Arg.Any<TimeRange>(), SortMetric.Duration, 0, 10,
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        viewModel.SeeAll.Category.Should().BeSameAs(viewModel.Albums);
    }

    [Fact]
    public async Task LoadInsights_CoversTheSelectedRangeUpToNow()
    {
        var statistics = Substitute.For<IStatisticsService>();
        StubRankings(statistics, Overview(TimeSpan.Zero, 0));
        var viewModel = CreateViewModel(statistics);
        var now = _time.GetUtcNow().UtcDateTime;

        await viewModel.LoadInsightsAsync();

        var range = new TimeRange(now.AddDays(-30), now);
        await statistics.Received(1).GetOverviewAsync(range,
            new RankingMetrics(SortMetric.PlayCount, SortMetric.Duration, SortMetric.PlayCount, SortMetric.PlayCount),
            10, Arg.Any<CancellationToken>());
        await statistics.DidNotReceiveWithAnyArgs().GetTopSongsAsync(default!, default, default, default);
    }

    [Fact]
    public async Task ChangingSortDuringDashboardLoad_PreservesTheNewRanking()
    {
        var statistics = Substitute.For<IStatisticsService>();
        var longest = new SongStats(new Song { Title = "Longest" }, 1, TimeSpan.FromHours(1), 1);
        var popular = new SongStats(new Song { Title = "Popular" }, 2, TimeSpan.FromMinutes(1), 1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<StatisticsOverview>(TaskCreationOptions.RunContinuationsAsynchronously);
        statistics.GetOverviewAsync(Arg.Any<TimeRange>(), Arg.Any<RankingMetrics>(), 10, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                started.SetResult();
                return response.Task;
            });
        statistics.GetTopSongsAsync(Arg.Any<TimeRange>(), SortMetric.Duration, 0, 10, null, Arg.Any<CancellationToken>())
            .Returns(new StatisticsPage<SongStats>([longest], 2));

        using var viewModel = CreateViewModel(statistics);
        var load = viewModel.LoadInsightsAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await viewModel.Songs.Sort.ChangeCommand.ExecuteAsync(SortMetric.Duration);
        response.SetResult(Overview(TimeSpan.FromMinutes(2)) with { Songs = new([popular], 2) });
        await load;

        viewModel.Songs.TopItems.Should().ContainSingle().Which.Should().BeOfType<TopSongItem>()
            .Which.Title.Should().Be("Longest");
        viewModel.UniqueSongsPlayed.Should().Be(2);
    }

    [Fact]
    public async Task ResetListenHistory_WhenClearingFails_TellsTheUser()
    {
        var statistics = Substitute.For<IStatisticsService>();
        var listening = Substitute.For<IListeningService>();
        var ui = Substitute.For<IUIService>();
        ui.ShowConfirmationDialogAsync(default!, default!, default, default, default).ReturnsForAnyArgs(true);
        listening.ClearListenHistoryAsync().Returns(Task.FromException(new IOException("Database locked")));
        var viewModel = CreateViewModel(statistics, listening: listening, ui: ui);

        await viewModel.ResetListenHistoryCommand.ExecuteAsync(null);

        await ui.Received(1).ShowMessageDialogAsync(Arg.Any<string>(), Arg.Any<string>());
        await statistics.DidNotReceiveWithAnyArgs().GetOverviewAsync(default!, default!, default, default);
    }

    private static StatisticsOverview Overview(TimeSpan total, int playedSongs = 1) =>
        new(total, new(DayOfWeek.Monday, 12), [], new([], playedSongs), new([], 0), new([], 0), new([], 0));

    private static void StubRankings(IStatisticsService statistics, StatisticsOverview overview)
    {
        statistics.GetOverviewAsync(Arg.Any<TimeRange>(), Arg.Any<RankingMetrics>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(overview);
        statistics.GetTopSongsAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(overview.Songs);
        statistics.GetTopArtistsAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(overview.Artists);
        statistics.GetTopAlbumsAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(overview.Albums);
        statistics.GetTopGenresAsync(Arg.Any<TimeRange>(), Arg.Any<SortMetric>(), Arg.Any<int>(),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(overview.Genres);
    }

    private InsightsViewModel CreateViewModel(IStatisticsService statistics, SettingsService? settings = null,
        IListeningService? listening = null, IUIService? ui = null)
    {
        if (settings is null)
        {
            settings = TestSettings.Create();
            settings.Set(ListSettings.SongsPerPage, 25);
        }

        return new InsightsViewModel(statistics,
            Substitute.For<ILibraryNotifier>(), new ImmediateDispatcher(), Substitute.For<IMusicNavigationService>(),
            listening ?? Substitute.For<IListeningService>(), ui ?? Substitute.For<IUIService>(), settings,
            NullLogger<InsightsViewModel>.Instance, _time);
    }
}
