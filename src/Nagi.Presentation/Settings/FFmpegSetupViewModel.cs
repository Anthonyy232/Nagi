using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Settings;

public enum FFmpegSetupStatus
{
    NotDetected,
    Checking,
    Detected,
    StillNotDetected
}

public partial class FFmpegSetupViewModel(Func<Task<bool>> isInstalled, ILogger logger) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsChecking), nameof(IsDetected), nameof(IsMissing))]
    public partial FFmpegSetupStatus Status { get; private set; }

    public bool IsChecking => Status == FFmpegSetupStatus.Checking;

    public bool IsDetected => Status == FFmpegSetupStatus.Detected;

    public bool IsMissing => Status is FFmpegSetupStatus.NotDetected or FFmpegSetupStatus.StillNotDetected;

    public string StatusText => Status switch
    {
        FFmpegSetupStatus.Checking => Strings.FFmpeg_Status_Checking,
        FFmpegSetupStatus.Detected => Strings.FFmpeg_Status_Detected,
        FFmpegSetupStatus.StillNotDetected => Strings.FFmpeg_Status_StillNotDetected,
        _ => Strings.FFmpeg_Status_NotDetected
    };

    public async Task<bool> RecheckAsync()
    {
        Status = FFmpegSetupStatus.Checking;
        bool detected;
        try
        {
            detected = await isInstalled();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to check FFmpeg availability");
            detected = false;
        }
        Status = detected ? FFmpegSetupStatus.Detected : FFmpegSetupStatus.StillNotDetected;
        return Status == FFmpegSetupStatus.Detected;
    }
}
