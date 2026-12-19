using Nagi.Core.Model;
using System.Globalization;
using Nagi.Core.Platform;

namespace Nagi.Core.Playlists;

public static class SmartPlaylistRuleValue
{
    private enum Format
    {
        Plain,
        Number,
        Date
    }

    public static string? ToStoredValue(SmartPlaylistField field, SmartPlaylistOperator ruleOperator, string? value) =>
        FormatOf(field, ruleOperator) switch
        {
            Format.Number when double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) && double.IsFinite(number) =>
                number.ToString("R", CultureInfo.InvariantCulture),
            Format.Date when DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.RoundtripKind, out var date) =>
                NormalizeDate(date).ToString("O", CultureInfo.InvariantCulture),
            _ => TextNormalizer.Normalize(value)
        };

    public static string ToDisplayValue(SmartPlaylistField field, SmartPlaylistOperator ruleOperator, string? value) =>
        FormatOf(field, ruleOperator) switch
        {
            Format.Number when TryParseNumber(value, out var number) => number.ToString("R", CultureInfo.CurrentCulture),
            Format.Date when TryParseDate(value, out var date) =>
                date.ToString(date.TimeOfDay == TimeSpan.Zero ? "d" : "g", CultureInfo.CurrentCulture),
            _ => value ?? string.Empty
        };

    public static bool TryParseNumber(string? value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    public static bool TryParseDate(string? value, out DateTime date)
    {
        if (!DateTime.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date)) return false;
        date = NormalizeDate(date);
        return true;
    }

    private static DateTime NormalizeDate(DateTime date) => date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;

    private static Format FormatOf(SmartPlaylistField field, SmartPlaylistOperator ruleOperator) =>
        SmartPlaylistFields.KindOf(field) switch
        {
            SmartPlaylistFieldKind.Decimal => Format.Number,
            SmartPlaylistFieldKind.Date when ruleOperator is SmartPlaylistOperator.GreaterThan
                or SmartPlaylistOperator.LessThan or SmartPlaylistOperator.IsInRange => Format.Date,
            _ => Format.Plain
        };
}
