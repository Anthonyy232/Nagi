using CommunityToolkit.Mvvm.ComponentModel;

namespace Nagi.Presentation.Player;

public sealed partial class SleepTimerDialogViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAccept))]
    public partial double Minutes { get; set; } = ListeningMinutes.Default;

    [ObservableProperty] public partial bool FinishTrack { get; set; } = true;

    public bool CanAccept => ListeningMinutes.IsValid(Minutes);
}
