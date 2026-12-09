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
        return SongQuery.Matching(context, ApplyRuleFilters(context.Songs.AsNoTracking(), smartPlaylist, utcNow), searchTerm);
    }

    private static IQueryable<Song> ApplyRuleFilters(IQueryable<Song> query, SmartPlaylist smartPlaylist, DateTime utcNow)
    {
        if (smartPlaylist.MatchAllRules)
        {
            foreach (var rule in smartPlaylist.Rules)
            {
                var predicate = BuildRulePredicate(rule, utcNow);
                if (predicate != null)
                    query = query.Where(predicate);
            }
        }
        else
        {
            var predicates = smartPlaylist.Rules
                .Select(rule => BuildRulePredicate(rule, utcNow))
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

    internal static Expression<Func<Song, bool>>? BuildRulePredicate(SmartPlaylistRule rule, DateTime utcNow)
    {
        if (!SmartPlaylistFields.Allows(rule.Field, rule.Operator)) return null;

        return rule.Field switch
        {
            SmartPlaylistField.Title => BuildTextPredicate(s => s.Title, rule),
            SmartPlaylistField.Artist => BuildArtistPredicate(rule),
            SmartPlaylistField.Album => BuildTextPredicate(s => s.Album != null ? s.Album.Title : null, rule),
            SmartPlaylistField.Composer => BuildTextPredicate(s => s.Composer, rule),
            SmartPlaylistField.Comment => BuildTextPredicate(s => s.Comment, rule),
            SmartPlaylistField.Grouping => BuildTextPredicate(s => s.Grouping, rule),
            SmartPlaylistField.Tag when rule.TagName is { } tag =>
                BuildTextPredicate(s => MusicDbContext.JsonExtract(s.Tags, SongTags.PathOf(tag)), rule),

            SmartPlaylistField.Genre => BuildGenrePredicate(rule),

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
        BuildTextPredicate(rule, matches => CombineSelector(selector, matches));

    private static Expression<Func<Song, bool>>? BuildGenrePredicate(SmartPlaylistRule rule) =>
        BuildTextPredicate(rule, matches =>
        {
            var genreMatches = CombineSelector((Genre g) => g.Name, matches);
            return AnyOf(s => s.Genres, genreMatches);
        });

    private static Expression<Func<Song, bool>>? BuildArtistPredicate(SmartPlaylistRule rule) =>
        BuildTextPredicate(rule, matches =>
        {
            var artistMatches = CombineSelector((SongArtist sa) => sa.Artist.Name, matches);
            return AnyOf(s => s.SongArtists, artistMatches);
        });

    private static Expression<Func<Song, bool>>? BuildTextPredicate(SmartPlaylistRule rule,
        Func<Expression<Func<string?, bool>>, Expression<Func<Song, bool>>> songMatches)
    {
        var value = (rule.Value ?? string.Empty).ToLowerInvariant();

        // ToLower() becomes SQLite lower(), which the connection interceptor makes Unicode-aware.
        Expression<Func<string?, bool>>? matches = rule.Operator switch
        {
            SmartPlaylistOperator.Is or SmartPlaylistOperator.IsNot =>
                v => v != null && v.ToLower() == value,
            SmartPlaylistOperator.Contains or SmartPlaylistOperator.DoesNotContain =>
                v => v != null && v.ToLower().Contains(value),
            SmartPlaylistOperator.StartsWith => v => v != null && v.ToLower().StartsWith(value),
            SmartPlaylistOperator.EndsWith => v => v != null && v.ToLower().EndsWith(value),
            _ => null
        };
        if (matches == null) return null;

        var predicate = songMatches(matches);
        return rule.Operator is SmartPlaylistOperator.IsNot or SmartPlaylistOperator.DoesNotContain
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

        // A range translates to SQL better than Math.Abs.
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

    private static Expression<Func<Song, bool>> AnyOf<T>(Expression<Func<Song, ICollection<T>>> collection,
        Expression<Func<T, bool>> matches) =>
        Expression.Lambda<Func<Song, bool>>(
            Expression.Call(new Func<IEnumerable<T>, Func<T, bool>, bool>(Enumerable.Any).Method, collection.Body, matches),
            collection.Parameters);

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
