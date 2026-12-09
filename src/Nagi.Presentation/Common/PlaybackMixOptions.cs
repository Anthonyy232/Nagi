using Nagi.Core.Playback;

namespace Nagi.Presentation.Common;

public sealed record PlaybackMixOptions(int Minutes, ShuffleMode Mode, int AvoidRecentDays);
