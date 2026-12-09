namespace Nagi.Core.Platform;

public static class DurationFormatter
{
    public static string Format(TimeSpan timeSpan)
    {
        if (timeSpan.TotalHours >= 100)
            return $"{(int)timeSpan.TotalHours}h {timeSpan.Minutes}m";

        // TotalHours, not the 'h' specifier, which wraps at 24 hours.
        if (timeSpan.TotalHours >= 1)
            return $"{(int)timeSpan.TotalHours}:{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";

        return timeSpan.ToString(@"m\:ss");
    }
}
