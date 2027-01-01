using Nagi.Core.Model;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Nagi.Core.Data;
using Nagi.Core.Library;

namespace Nagi.Core.Playlists;

internal static class SmartPlaylistQueryBuilder
{
    public static IQueryable<Song> BuildQuery(MusicDbContext context, SmartPlaylist smartPlaylist, DateTime utcNow,
        bool ignoreArticles, string? searchTerm = null, SongSortOrder? sortOrderOverride = null)
    {
        var query = BuildCountQuery(context, smartPlaylist, utcNow, searchTerm).Include(s => s.Album);
        return SongQuery.Sort(query, sortOrderOverride ?? smartPlaylist.SortOrder, ignoreArticles, sortTag: smartPlaylist.SortTag);
    }

    public static IQueryable<Song> BuildCountQuery(MusicDbContext context, SmartPlaylist smartPlaylist, DateTime utcNow,
        string? searchTerm = null)
    {
        return SongQuery.Matching(context, ApplyRuleFilters(context, smartPlaylist, utcNow), searchTerm);
    }

    public static Task<int> CountAsync(MusicDbContext context, SmartPlaylist playlist, DateTime utcNow,
        CancellationToken token = default)
    {
        if (playlist.Rules.Count == 1 && playlist.Rules.First() is
            { Field: SmartPlaylistField.Genre or SmartPlaylistField.Artist } rule &&
            SmartPlaylistFields.Allows(rule.Field, rule.Operator) && !IsExclusion(rule) && TextPattern(rule) is { } pattern)
        {
            var matches = rule.Field == SmartPlaylistField.Genre
                ? SongsWithGenre(context, pattern)
                : SongQuery.ArtistSongIds(context, MatchingArtists(context, pattern));
            return matches.Distinct().CountAsync(token);
        }

        return BuildCountQuery(context, playlist, utcNow).CountAsync(token);
    }

    private static IQueryable<Song> ApplyRuleFilters(MusicDbContext context, SmartPlaylist smartPlaylist, DateTime utcNow)
    {
        var query = context.Songs.AsNoTracking();
        if (smartPlaylist.MatchAllRules)
        {
            var hasSongFilter = smartPlaylist.Rules.Any(rule =>
                rule.Field is not (SmartPlaylistField.Artist or SmartPlaylistField.Genre));
            foreach (var rule in smartPlaylist.Rules)
            {
                var checkPerSong = rule.Field == SmartPlaylistField.Genre ? smartPlaylist.Rules.Count > 1 : hasSongFilter;
                var predicate = BuildRulePredicate(context, rule, utcNow, checkPerSong);
                if (predicate != null)
                    query = query.Where(predicate);
            }
        }
        else
        {
            var predicates = smartPlaylist.Rules
                .Select(rule => BuildRulePredicate(context, rule, utcNow))
                .OfType<Expression<Func<Song, bool>>>()
                .ToList();

            if (predicates.Count > 0)
            {
                var combined = predicates.Aggregate(CombineWithOr);
                query = query.Where(combined);
            }
        }

        return query;
    }

    internal static Expression<Func<Song, bool>>? BuildRulePredicate(MusicDbContext context, SmartPlaylistRule rule,
        DateTime utcNow, bool checkPerSong = false)
    {
        if (!SmartPlaylistFields.Allows(rule.Field, rule.Operator)) return null;

        return rule.Field switch
        {
            SmartPlaylistField.Title => BuildTextPredicate(s => s.Title, rule),
            SmartPlaylistField.Artist => BuildArtistPredicate(context, rule, checkPerSong),
            SmartPlaylistField.Album => BuildAlbumPredicate(context, rule),
            SmartPlaylistField.Composer => BuildTextPredicate(s => s.Composer, rule),
            SmartPlaylistField.Comment => BuildTextPredicate(s => s.Comment, rule),
            SmartPlaylistField.Grouping => BuildTextPredicate(s => s.Grouping, rule),
            SmartPlaylistField.Tag when rule.TagName is { } tag =>
                BuildTextPredicate(s => MusicDbContext.JsonExtract(s.Tags, SongTags.PathOf(tag)), rule),

            SmartPlaylistField.Genre => BuildGenrePredicate(context, rule, checkPerSong),

            SmartPlaylistField.PlayCount => BuildNumericPredicate(s => s.PlayCount, rule),
            SmartPlaylistField.SkipCount => BuildNumericPredicate(s => s.SkipCount, rule),
            SmartPlaylistField.Rating => BuildNumericPredicate(s => s.Rating, rule),
            SmartPlaylistField.Year => BuildNumericPredicate(s => s.Year, rule),
            SmartPlaylistField.TrackNumber => BuildNumericPredicate(s => s.TrackNumber, rule),
            SmartPlaylistField.DiscNumber => BuildNumericPredicate(s => s.DiscNumber, rule),
            SmartPlaylistField.Bpm => BuildDoublePredicate(s => s.Bpm, rule),
            SmartPlaylistField.Duration => BuildDurationPredicate(rule),
            SmartPlaylistField.Bitrate => BuildNumericPredicate(s => s.Bitrate, rule),
            SmartPlaylistField.SampleRate => BuildNumericPredicate(s => s.SampleRate, rule),

            SmartPlaylistField.IsLoved => BuildBooleanPredicate(s => s.IsLoved, rule),
            SmartPlaylistField.HasLyrics => BuildBooleanPredicate(s => !string.IsNullOrEmpty(s.LrcFilePath) || s.EmbeddedLyrics != null, rule),

            SmartPlaylistField.DateAdded => BuildDatePredicate(s => s.DateAddedToLibrary, rule, utcNow),
            SmartPlaylistField.LastPlayed => BuildDatePredicate(s => s.LastPlayedDate, rule, utcNow),
            SmartPlaylistField.FileCreatedDate => BuildDatePredicate(s => s.FileCreatedDate, rule, utcNow),
            SmartPlaylistField.FileModifiedDate => BuildDatePredicate(s => s.FileModifiedDate, rule, utcNow),

            _ => null
        };
    }

    private static Expression<Func<Song, bool>>? BuildTextPredicate(
        Expression<Func<Song, string?>> selector, SmartPlaylistRule rule) =>
        BuildTextPredicate(rule, pattern => CombineSelector(selector, v => v != null && LikePatternHelper.MatchesRule(v, pattern)));

    private static Expression<Func<Song, bool>>? BuildGenrePredicate(MusicDbContext context, SmartPlaylistRule rule,
        bool checkPerSong) =>
        BuildTextPredicate(rule, pattern =>
        {
            var songs = SongsWithGenre(context, pattern);
            return checkPerSong ? s => songs.Any(id => id == s.Id) : s => songs.Contains(s.Id);
        });

    private static IQueryable<Guid> SongsWithGenre(MusicDbContext context, string pattern) =>
        SongQuery.GenreSongIds(context, context.Genres.Where(g => LikePatternHelper.MatchesRule(g.Name, pattern)).Select(g => g.Id));

    private static IQueryable<Guid> MatchingArtists(MusicDbContext context, string pattern) =>
        context.Artists.Where(a => LikePatternHelper.MatchesRule(a.Name, pattern)).Select(a => a.Id);

    private static Expression<Func<Song, bool>>? BuildArtistPredicate(MusicDbContext context, SmartPlaylistRule rule,
        bool checkPerSong) =>
        BuildTextPredicate(rule, pattern =>
        {
            var artists = MatchingArtists(context, pattern);
            if (checkPerSong)
                return s => s.SongArtists.Any(link => artists.Contains(EF.Functions.Collate(link.ArtistId, "NOCASE")));

            var songs = SongQuery.ArtistSongIds(context, artists);
            return s => songs.Contains(s.Id);
        });

    private static Expression<Func<Song, bool>>? BuildAlbumPredicate(MusicDbContext context, SmartPlaylistRule rule) =>
        BuildTextPredicate(rule, pattern =>
        {
            var albums = context.Albums.Where(a => LikePatternHelper.MatchesRule(a.Title, pattern)).Select(a => a.Id);
            return s => s.AlbumId.HasValue && albums.Contains(s.AlbumId.Value);
        });

    private static bool IsExclusion(SmartPlaylistRule rule) =>
        rule.Operator is SmartPlaylistOperator.IsNot or SmartPlaylistOperator.DoesNotContain;

    private static string? TextPattern(SmartPlaylistRule rule)
    {
        var value = LikePatternHelper.Escape(rule.Value?.ToLowerInvariant() ?? string.Empty);
        return rule.Operator switch
        {
            SmartPlaylistOperator.Is or SmartPlaylistOperator.IsNot => value,
            SmartPlaylistOperator.Contains or SmartPlaylistOperator.DoesNotContain => $"%{value}%",
            SmartPlaylistOperator.StartsWith => $"{value}%",
            SmartPlaylistOperator.EndsWith => $"%{value}",
            _ => null
        };
    }

    private static Expression<Func<Song, bool>>? BuildTextPredicate(SmartPlaylistRule rule,
        Func<string, Expression<Func<Song, bool>>> songMatches)
    {
        if (TextPattern(rule) is not { } pattern) return null;
        var predicate = songMatches(pattern);
        return IsExclusion(rule)
            ? Expression.Lambda<Func<Song, bool>>(Expression.Not(predicate.Body), predicate.Parameters)
            : predicate;
    }

    private static Expression<Func<Song, bool>>? BuildNumericPredicate(
        Expression<Func<Song, int?>> selector, SmartPlaylistRule rule)
    {
        if (!int.TryParse(rule.Value, out var value)) return null;

        return rule.Operator switch
        {
            SmartPlaylistOperator.Equals => CombineSelector(selector, v => v.HasValue && v.Value == value),
            SmartPlaylistOperator.NotEquals => CombineSelector(selector, v => !v.HasValue || v.Value != value),
            SmartPlaylistOperator.GreaterThan => CombineSelector(selector, v => v.HasValue && v.Value > value),
            SmartPlaylistOperator.LessThan => CombineSelector(selector, v => v.HasValue && v.Value < value),
            SmartPlaylistOperator.GreaterThanOrEqual => CombineSelector(selector, v => v.HasValue && v.Value >= value),
            SmartPlaylistOperator.LessThanOrEqual => CombineSelector(selector, v => v.HasValue && v.Value <= value),
            SmartPlaylistOperator.IsInRange when int.TryParse(rule.SecondValue, out var value2) =>
                CombineSelector(selector, v => v.HasValue && v.Value >= value && v.Value <= value2),
            _ => null
        };
    }

    private static Expression<Func<Song, bool>>? BuildDoublePredicate(
        Expression<Func<Song, double?>> selector, SmartPlaylistRule rule)
    {
        if (!SmartPlaylistRuleValue.TryParseNumber(rule.Value, out var value)) return null;

        const double epsilon = 0.5;

        return rule.Operator switch
        {
            SmartPlaylistOperator.Equals => CombineSelector(selector, v => v.HasValue && v.Value >= value - epsilon && v.Value <= value + epsilon),
            SmartPlaylistOperator.NotEquals => CombineSelector(selector, v => !v.HasValue || v.Value < value - epsilon || v.Value > value + epsilon),
            SmartPlaylistOperator.GreaterThan => CombineSelector(selector, v => v.HasValue && v.Value > value),
            SmartPlaylistOperator.LessThan => CombineSelector(selector, v => v.HasValue && v.Value < value),
            SmartPlaylistOperator.GreaterThanOrEqual => CombineSelector(selector, v => v.HasValue && v.Value >= value),
            SmartPlaylistOperator.LessThanOrEqual => CombineSelector(selector, v => v.HasValue && v.Value <= value),
            SmartPlaylistOperator.IsInRange when SmartPlaylistRuleValue.TryParseNumber(rule.SecondValue, out var value2) =>
                CombineSelector(selector, v => v.HasValue && v.Value >= value && v.Value <= value2),
            _ => null
        };
    }

    private static Expression<Func<Song, bool>>? BuildDurationPredicate(SmartPlaylistRule rule)
    {
        if (!TryParseSecondsAsTicks(rule.Value, out var durationTicks)) return null;

        return rule.Operator switch
        {
            SmartPlaylistOperator.Equals => s => s.DurationTicks == durationTicks,
            SmartPlaylistOperator.NotEquals => s => s.DurationTicks != durationTicks,
            SmartPlaylistOperator.GreaterThan => s => s.DurationTicks > durationTicks,
            SmartPlaylistOperator.LessThan => s => s.DurationTicks < durationTicks,
            SmartPlaylistOperator.GreaterThanOrEqual => s => s.DurationTicks >= durationTicks,
            SmartPlaylistOperator.LessThanOrEqual => s => s.DurationTicks <= durationTicks,
            SmartPlaylistOperator.IsInRange when TryParseSecondsAsTicks(rule.SecondValue, out var upperTicks) =>
                s => s.DurationTicks >= durationTicks && s.DurationTicks <= upperTicks,
            _ => null
        };
    }

    private static bool TryParseSecondsAsTicks(string? value, out long ticks)
    {
        ticks = 0;
        if (!SmartPlaylistRuleValue.TryParseNumber(value, out var seconds)) return false;
        try
        {
            ticks = TimeSpan.FromSeconds(seconds).Ticks;
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static Expression<Func<Song, bool>>? BuildBooleanPredicate(
        Expression<Func<Song, bool>> selector, SmartPlaylistRule rule)
    {
        return rule.Operator switch
        {
            SmartPlaylistOperator.IsTrue => selector,
            SmartPlaylistOperator.IsFalse => CombineSelector(selector, v => !v),
            _ => null
        };
    }

    private static Expression<Func<Song, bool>>? BuildDatePredicate(
        Expression<Func<Song, DateTime?>> selector, SmartPlaylistRule rule, DateTime utcNow)
    {
        if (rule.Operator is SmartPlaylistOperator.IsInTheLast or SmartPlaylistOperator.IsNotInTheLast)
        {
            if (!int.TryParse(rule.Value, out var days) || days < 0) return null;
            if (days > (utcNow - DateTime.MinValue).TotalDays) return null;
            var threshold = utcNow.AddDays(-days);
            return rule.Operator == SmartPlaylistOperator.IsInTheLast
                ? CombineSelector(selector, v => v.HasValue && v.Value >= threshold)
                : CombineSelector(selector, v => !v.HasValue || v.Value < threshold);
        }

        return rule.Operator switch
        {
            SmartPlaylistOperator.GreaterThan when SmartPlaylistRuleValue.TryParseDate(rule.Value, out var date) =>
                CombineSelector(selector, v => v.HasValue && v.Value > date),
            SmartPlaylistOperator.LessThan when SmartPlaylistRuleValue.TryParseDate(rule.Value, out var date) =>
                CombineSelector(selector, v => v.HasValue && v.Value < date),
            SmartPlaylistOperator.IsInRange when SmartPlaylistRuleValue.TryParseDate(rule.Value, out var date1) &&
                                                 SmartPlaylistRuleValue.TryParseDate(rule.SecondValue, out var date2) =>
                CombineSelector(selector, v => v.HasValue && v.Value >= date1 && v.Value <= date2),
            _ => null
        };
    }

    private static Expression<Func<TSource, bool>> CombineSelector<TSource, T>(
        Expression<Func<TSource, T>> selector,
        Expression<Func<T, bool>> predicate)
    {
        var body = ReplacingExpressionVisitor.Replace(predicate.Parameters[0], selector.Body, predicate.Body);
        return Expression.Lambda<Func<TSource, bool>>(body, selector.Parameters);
    }

    private static Expression<Func<Song, bool>> CombineWithOr(
        Expression<Func<Song, bool>> left,
        Expression<Func<Song, bool>> right)
    {
        var rightBody = ReplacingExpressionVisitor.Replace(right.Parameters[0], left.Parameters[0], right.Body);
        return Expression.Lambda<Func<Song, bool>>(Expression.OrElse(left.Body, rightBody), left.Parameters);
    }
}
