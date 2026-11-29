using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Player;

public static class PlayerSettings
{
    public static readonly Setting<bool> PlayerAnimation = Setting.Value("PlayerAnimationEnabled", true);
    public static readonly Setting<bool> ShowCoverArtInTrayFlyout = Setting.Value("ShowCoverArtInTrayFlyout", true);

    /// <summary>Every player button in order, shown or not, with a separator between playback and the rest.</summary>
    public static readonly Setting<List<PlayerButtonSetting>> PlayerButtons =
        Setting.Json("PlayerButtonSettings", DefaultPlayerButtons,
            saved => IToggleItem.MergeWithDefaults(saved, DefaultPlayerButtons(), item => item.Id));

    public static readonly Setting<QueueDisplaySettings> QueueDisplay =
        Setting.Json("QueueDisplaySettings", () => new QueueDisplaySettings());

    private static List<PlayerButtonSetting> DefaultPlayerButtons() =>
    [
        new() { Id = PlayerButtonIds.Shuffle, DisplayName = Strings.Settings_Button_Shuffle, Icon = AppIcon.Shuffle, IsEnabled = true },
        new() { Id = PlayerButtonIds.Previous, DisplayName = Strings.Settings_Button_Previous, Icon = AppIcon.Previous, IsEnabled = true },
        new() { Id = PlayerButtonIds.PlayPause, DisplayName = Strings.Settings_Button_PlayPause, Icon = AppIcon.Play, IsEnabled = true },
        new() { Id = PlayerButtonIds.Next, DisplayName = Strings.Settings_Button_Next, Icon = AppIcon.Next, IsEnabled = true },
        new() { Id = PlayerButtonIds.Repeat, DisplayName = Strings.Settings_Button_Repeat, Icon = AppIcon.RepeatAll, IsEnabled = true },
        new() { Id = PlayerButtonIds.Separator, DisplayName = Strings.Settings_Button_Divider, IsEnabled = true },
        new() { Id = PlayerButtonIds.Lyrics, DisplayName = Strings.Settings_Button_Lyrics, Icon = AppIcon.Lyrics, IsEnabled = true },
        new() { Id = PlayerButtonIds.Queue, DisplayName = Strings.Settings_Button_Queue, Icon = AppIcon.Queue, IsEnabled = true },
        new() { Id = PlayerButtonIds.FullScreen, DisplayName = Strings.Settings_Button_FullScreen, Icon = AppIcon.FullScreen, IsEnabled = true },
        new() { Id = PlayerButtonIds.Volume, DisplayName = Strings.Settings_Button_Volume, Icon = AppIcon.VolumeHigh, IsEnabled = true }
    ];
}
