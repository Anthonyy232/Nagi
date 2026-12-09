using Nagi.Core.Playback;

namespace Nagi.Presentation.Player;

public static class ListeningMinutes
{
    public const int Default = 30;

    public static bool IsValid(double minutes) =>
        minutes is >= 1 and <= PlaybackLimits.MaxScheduledMinutes && minutes == Math.Truncate(minutes);
}
