using Nagi.Core.Model;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Insights;

public sealed class SourceSegment
{
    public string Label { get; init; } = string.Empty;
    public double Percentage { get; init; }
    public string PercentageText { get; init; } = string.Empty;
    public PlaybackContextType ContextType { get; init; }

    public override string ToString() => Label;
}

public abstract class InsightsRankedItem
{
    public int Rank { get; init; }
    public string StatText { get; init; } = string.Empty;
}

public sealed class TopSongItem : InsightsRankedItem
{
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string? ArtworkUri { get; init; }

    public override string ToString() => $"{Title} — {Artist}";
}

public sealed class TopArtistItem : InsightsRankedItem
{
    public Guid ArtistId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? ImageUri { get; init; }
    public IRelayCommand<TopArtistItem>? Command { get; init; }

    public override string ToString() => Name;
}

public sealed class TopAlbumItem : InsightsRankedItem
{
    public Guid AlbumId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string ArtistName { get; init; } = string.Empty;
    public string? ArtworkUri { get; init; }
    public IRelayCommand<TopAlbumItem>? Command { get; init; }

    public override string ToString() => $"{Title} — {ArtistName}";
}

public sealed class TopGenreItem : InsightsRankedItem
{
    public Guid GenreId { get; init; }
    public string Name { get; init; } = string.Empty;
    public IRelayCommand<TopGenreItem>? Command { get; init; }

    public override string ToString() => Name;
}

public sealed record InsightsTimeRange(string Label, Func<DateTime, DateTime>? Start);

public partial class InsightsViewModel : ObservableObject, IDisposable
{
    private const int TopCount = 10;

    private static readonly InsightsTimeRange Last30Days = new(Strings.Insights_TimeRange_Last30Days, now => now.AddDays(-30));

    private readonly IStatisticsService _statisticsService;
    private readonly IMusicNavigationService _navigationService;
    private readonly IListeningService _listening;
    private readonly IUIService _uiService;
    private readonly ILogger<InsightsViewModel> _logger;
    private readonly TimeProvider _timeProvider;
    private CancellationTokenSource? _loadCts;
    private InsightsTimeRange _selectedTimeRange = Last30Days;

    public InsightsViewModel(
        IStatisticsService statisticsService,
        ILibraryNotifier libraryNotifier,
        IDispatcherService dispatcherService,
        IMusicNavigationService navigationService,
        IListeningService listening,
        IUIService uiService,
        SettingsService settingsService,
        ILogger<InsightsViewModel> logger,
        TimeProvider? timeProvider = null)
    {
        _statisticsService = statisticsService;
        _navigationService = navigationService;
        _listening = listening;
        _uiService = uiService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        Songs = new InsightsCategoryViewModel(this, Strings.InsightsPage_TopSongs, SortMetric.PlayCount,
            async (range, metric, offset, limit, searchTerm, ct) => SongItems(
                await _statisticsService.GetTopSongsAsync(range, metric, offset, limit, searchTerm, ct), metric), logger);
        Artists = new InsightsCategoryViewModel(this, Strings.InsightsPage_TopArtists, SortMetric.Duration,
            async (range, metric, offset, limit, searchTerm, ct) => ArtistItems(
                await _statisticsService.GetTopArtistsAsync(range, metric, offset, limit, searchTerm, ct), metric), logger);
        Albums = new InsightsCategoryViewModel(this, Strings.InsightsPage_TopAlbums, SortMetric.PlayCount,
            async (range, metric, offset, limit, searchTerm, ct) => AlbumItems(
                await _statisticsService.GetTopAlbumsAsync(range, metric, offset, limit, searchTerm, ct), metric), logger);
        Genres = new InsightsCategoryViewModel(this, Strings.InsightsPage_TopGenres, SortMetric.PlayCount,
            async (range, metric, offset, limit, searchTerm, ct) => GenreItems(
                await _statisticsService.GetTopGenresAsync(range, metric, offset, limit, searchTerm, ct), metric), logger);
        Categories = [Songs, Artists, Albums, Genres];
        SeeAll = new InsightsSeeAllViewModel(BuildTimeRange, libraryNotifier, settingsService, dispatcherService,
            logger);
    }

    private static StatisticsPage<InsightsRankedItem> SongItems(StatisticsPage<SongStats> page, SortMetric metric) =>
        ToItems(page, song => new TopSongItem
        {
            Rank = song.GlobalRank,
            Title = song.Song.Title,
            Artist = song.Song.ArtistName,
            ArtworkUri = song.Song.AlbumArtUriFromTrack,
            StatText = FormatStat(metric, song.TotalPlays, song.TotalDuration)
        });

    private StatisticsPage<InsightsRankedItem> ArtistItems(StatisticsPage<ArtistStats> page, SortMetric metric) =>
        ToItems(page, artist => new TopArtistItem
        {
            ArtistId = artist.Artist.Id,
            Rank = artist.GlobalRank,
            Name = artist.Artist.Name,
            ImageUri = artist.Artist.ImageUri,
            StatText = FormatStat(metric, artist.TotalPlays, artist.TotalDuration),
            Command = GoToArtistCommand
        });

    private StatisticsPage<InsightsRankedItem> AlbumItems(StatisticsPage<AlbumStats> page, SortMetric metric) =>
        ToItems(page, album => new TopAlbumItem
        {
            AlbumId = album.Album.Id,
            Rank = album.GlobalRank,
            Title = album.Album.Title,
            ArtistName = album.Album.ArtistName,
            ArtworkUri = album.Album.CoverArtUri,
            StatText = FormatStat(metric, album.TotalPlays, album.TotalDuration),
            Command = GoToAlbumCommand
        });

    private StatisticsPage<InsightsRankedItem> GenreItems(StatisticsPage<GenreStats> page, SortMetric metric) =>
        ToItems(page, genre => new TopGenreItem
        {
            GenreId = genre.Genre.Id,
            Rank = genre.GlobalRank,
            Name = genre.Genre.Name,
            StatText = FormatStat(metric, genre.TotalPlays, genre.TotalDuration),
            Command = GoToGenreCommand
        });

    public static IReadOnlyList<InsightsTimeRange> TimeRanges { get; } =
    [
        new(Strings.Insights_TimeRange_Last1Day, now => now.AddDays(-1)),
        new(Strings.Insights_TimeRange_Last7Days, now => now.AddDays(-7)),
        Last30Days,
        new(Strings.Insights_TimeRange_Last90Days, now => now.AddDays(-90)),
        new(Strings.Insights_TimeRange_LastYear, now => now.AddYears(-1)),
        new(Strings.Insights_TimeRange_AllTime, null)
    ];

    public InsightsTimeRange SelectedTimeRange
    {
        get => _selectedTimeRange;
        set
        {
            // ComboBox can clear its selection while it unloads.
            if (value is not null && SetProperty(ref _selectedTimeRange, value))
                _ = ReloadForTimeRangeAsync();
        }
    }

    private async Task ReloadForTimeRangeAsync()
    {
        if (SeeAll.IsOpen)
            SeeAll.CloseCommand.Execute(null);
        await LoadInsightsAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool HasData { get; set; }

    public bool ShowEmptyState => !IsLoading && !HasData;

    [ObservableProperty] public partial string TotalListenTimeText { get; set; } = "—";
    [ObservableProperty] public partial int UniqueSongsPlayed { get; set; }
    [ObservableProperty] public partial string PeakHourText { get; set; } = "—";
    [ObservableProperty] public partial string MostActiveDayText { get; set; } = "—";

    public InsightsCategoryViewModel Songs { get; }
    public InsightsCategoryViewModel Artists { get; }
    public InsightsCategoryViewModel Albums { get; }
    public InsightsCategoryViewModel Genres { get; }

    private IReadOnlyList<InsightsCategoryViewModel> Categories { get; }

    public InsightsSeeAllViewModel SeeAll { get; }

    [ObservableProperty]
    public partial ObservableRangeCollection<SourceSegment> SourceSegments { get; set; } = new();

    public async Task LoadInsightsAsync()
    {
        var newCts = new CancellationTokenSource();
        var ct = newCts.Token;
        var oldCts = Interlocked.Exchange(ref _loadCts, newCts);
        oldCts?.Cancel();
        oldCts?.Dispose();
        foreach (var category in Categories) category.CancelReload();

        IsLoading = true;
        HasData = false;

        try
        {
            var range = BuildTimeRange();

            var metrics = new RankingMetrics(Songs.Sort.Current, Artists.Sort.Current, Albums.Sort.Current, Genres.Sort.Current);
            var overview = await Task.Run(() => _statisticsService.GetOverviewAsync(range, metrics, TopCount, ct), ct);
            ct.ThrowIfCancellationRequested();

            TotalListenTimeText = FormatListenTime(overview.TotalListenTime);
            UniqueSongsPlayed = overview.Songs.TotalCount;
            PeakHourText = FormatHour(overview.Patterns.PeakHour);
            MostActiveDayText = CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(overview.Patterns.MostActiveDay);

            if (Songs.Sort.Current == metrics.Songs)
                Songs.TopItems.ReplaceRange(SongItems(overview.Songs, metrics.Songs).Items);
            if (Artists.Sort.Current == metrics.Artists)
                Artists.TopItems.ReplaceRange(ArtistItems(overview.Artists, metrics.Artists).Items);
            if (Albums.Sort.Current == metrics.Albums)
                Albums.TopItems.ReplaceRange(AlbumItems(overview.Albums, metrics.Albums).Items);
            if (Genres.Sort.Current == metrics.Genres)
                Genres.TopItems.ReplaceRange(GenreItems(overview.Genres, metrics.Genres).Items);

            var sources = overview.Sources;
            var totalCount = sources.Sum(s => s.Count);
            SourceSegments = new ObservableRangeCollection<SourceSegment>(totalCount > 0
                ? sources
                    .OrderByDescending(s => s.Count)
                    .Select(s => new SourceSegment
                    {
                        Label = FormatContextType(s.Type),
                        Percentage = Math.Round(s.Count * 100.0 / totalCount, 1),
                        PercentageText = Math.Round(s.Count * 100.0 / totalCount, 1).ToString("F1", CultureInfo.CurrentCulture) + "%",
                        ContextType = s.Type
                    })
                : Enumerable.Empty<SourceSegment>());

            HasData = UniqueSongsPlayed > 0 || Songs.TopItems.Count > 0;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Insights load canceled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load listening insights");
            if (!ct.IsCancellationRequested) HasData = false;
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ResetListenHistoryAsync()
    {
        var confirmed = await _uiService.ShowConfirmationDialogAsync(
            Strings.InsightsPage_Reset_Confirm_Title,
            Strings.InsightsPage_Reset_Confirm_Message,
            Strings.InsightsPage_Reset_Confirm_Button,
            defaultToCancel: true);

        if (!confirmed) return;

        await UserAction.RunAsync(async () =>
        {
            await _listening.ClearListenHistoryAsync();
            _logger.LogInformation("Listen history reset by user.");
            await LoadInsightsAsync();
        }, _logger, _uiService);
    }

    internal Task OnMetricChangedAsync(InsightsCategoryViewModel category) =>
        SeeAll.Category == category
            ? Task.WhenAll(SeeAll.OpenAsync(category), ReloadTopItemsAsync(category))
            : ReloadTopItemsAsync(category);

    [RelayCommand]
    private void GoToArtist(TopArtistItem item) =>
        _navigationService.OpenArtist(item.ArtistId);

    [RelayCommand]
    private void GoToAlbum(TopAlbumItem item) =>
        _navigationService.OpenAlbum(item.AlbumId);

    [RelayCommand]
    private void GoToGenre(TopGenreItem item) =>
        _navigationService.OpenGenre(item.GenreId, item.Name);

    private async Task ReloadTopItemsAsync(InsightsCategoryViewModel category)
    {
        var ct = category.RestartReload();
        try
        {
            var range = BuildTimeRange();
            var result = await Task.Run(() => category.LoadAsync(range, 0, TopCount, null, ct), ct);
            ct.ThrowIfCancellationRequested();
            category.TopItems.ReplaceRange(result.Items);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _logger.LogError(ex, "Failed to reload {Category}", category.Title); }
    }

    private static StatisticsPage<InsightsRankedItem> ToItems<TStats>(StatisticsPage<TStats> page, Func<TStats, InsightsRankedItem> create) =>
        new(page.Items.Select(create).ToList(), page.TotalCount);

    public void Dispose()
    {
        var cts = Interlocked.Exchange(ref _loadCts, null);
        cts?.Cancel();
        cts?.Dispose();
        foreach (var category in Categories) category.CancelReload();
        SeeAll.Dispose();
    }

    private TimeRange BuildTimeRange()
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return new TimeRange(SelectedTimeRange.Start?.Invoke(now), now);
    }

    private static string FormatStat(SortMetric metric, int plays, TimeSpan duration) =>
        metric == SortMetric.PlayCount
            ? ResourceFormatter.Format(Strings.InsightsPage_Plays, plays)
            : FormatListenTime(duration);

    private static string FormatListenTime(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return ResourceFormatter.Format(Strings.Insights_Format_HoursMinutes, (int)ts.TotalHours, ts.Minutes);
        return ResourceFormatter.Format(Strings.Insights_Format_MinutesSeconds, ts.Minutes, ts.Seconds);
    }

    private static string FormatHour(int hour)
    {
        var dt = new DateTime(2000, 1, 1, hour, 0, 0);
        return dt.ToString("h tt", CultureInfo.CurrentCulture);
    }

    private static string FormatContextType(PlaybackContextType type) => type switch
    {
        PlaybackContextType.Album => Strings.InsightsPage_Source_Albums,
        PlaybackContextType.Artist => Strings.InsightsPage_Source_Artists,
        PlaybackContextType.Playlist => Strings.InsightsPage_Source_Playlists,
        PlaybackContextType.SmartPlaylist => Strings.InsightsPage_Source_SmartPlaylists,
        PlaybackContextType.Folder => Strings.InsightsPage_Source_Folders,
        PlaybackContextType.Genre => Strings.InsightsPage_Source_Genres,
        PlaybackContextType.Search => Strings.InsightsPage_Source_Search,
        PlaybackContextType.Library => Strings.InsightsPage_Source_Library,
        PlaybackContextType.Transient => Strings.InsightsPage_Source_Files,
        _ => type.ToString()
    };
}
