using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Scanning;
using Nagi.Presentation.Common;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Shell;

public enum OnboardingStep
{
    Welcome,
    Library,
    Appearance,
    Listening,
    OnlineFeatures,
    Desktop,
    Sharing,
    Finish
}

public partial class OnboardingViewModel : ObservableObject
{
    private enum OnboardingLibraryState
    {
        NotStarted,
        Scanning,
        Ready,
        Failed
    }

    private readonly IApplicationLifecycle _applicationLifecycle;
    private readonly ILibraryFolderService _libraryFolders;
    private readonly IMusicServerService _musicServers;
    private readonly ILogger<OnboardingViewModel> _logger;
    private readonly IUIService _uiService;
    private readonly IFilePicker _filePicker;
    private readonly IDispatcherService _dispatcher;

    public OnboardingViewModel(ILibraryFolderService libraryFolders,
        IMusicServerService musicServers, IUIService uiService, IFilePicker filePicker,
        IApplicationLifecycle applicationLifecycle, IDispatcherService dispatcher, ILogger<OnboardingViewModel> logger)
    {
        _libraryFolders = libraryFolders;
        _musicServers = musicServers;
        _uiService = uiService;
        _filePicker = filePicker;
        _applicationLifecycle = applicationLifecycle;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnSettingsStep), nameof(IsOnFinishStep))]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand), nameof(GoNextCommand), nameof(GoToStepCommand),
        nameof(SkipSetupCommand))]
    public partial OnboardingStep CurrentStep { get; private set; }

    public bool IsOnSettingsStep => CurrentStep is > OnboardingStep.Library and < OnboardingStep.Finish;
    public bool IsOnFinishStep => CurrentStep == OnboardingStep.Finish;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScanning), nameof(IsLibraryReady), nameof(HasLibraryFailed),
        nameof(HasLibrarySource))]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand), nameof(GoNextCommand), nameof(GoToStepCommand),
        nameof(SkipSetupCommand), nameof(ChooseFolderCommand), nameof(ConnectServerCommand), nameof(FinishCommand))]
    private partial OnboardingLibraryState LibraryState { get; set; }

    [ObservableProperty] public partial string? LibrarySource { get; private set; }

    [ObservableProperty] public partial string ScanStatus { get; private set; } = string.Empty;

    [ObservableProperty] public partial double ScanPercentage { get; private set; }

    [ObservableProperty] public partial bool IsScanProgressIndeterminate { get; private set; }

    public bool IsScanning => LibraryState == OnboardingLibraryState.Scanning;
    public bool IsLibraryReady => LibraryState == OnboardingLibraryState.Ready;
    public bool HasLibraryFailed => LibraryState == OnboardingLibraryState.Failed;
    public bool HasLibrarySource => LibraryState is OnboardingLibraryState.Scanning or OnboardingLibraryState.Ready;

    private bool CanGoTo(OnboardingStep step)
    {
        if (step == CurrentStep || !Enum.IsDefined(step)) return false;
        if (step == OnboardingStep.Welcome) return !HasLibrarySource;
        return step <= OnboardingStep.Library || LibrarySource is not null;
    }

    private bool CanGoBack() => CanGoTo(CurrentStep - 1);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => CurrentStep--;

    private bool CanGoNext() => CanGoTo(CurrentStep + 1);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void GoNext() => CurrentStep++;

    [RelayCommand(CanExecute = nameof(CanGoTo))]
    private void GoToStep(OnboardingStep step) => CurrentStep = step;

    private bool CanSkipSetup() => CanGoTo(OnboardingStep.Finish);

    [RelayCommand(CanExecute = nameof(CanSkipSetup))]
    private void SkipSetup() => CurrentStep = OnboardingStep.Finish;

    private bool CanChooseLibrary() => !HasLibrarySource;

    [RelayCommand(CanExecute = nameof(CanChooseLibrary))]
    private async Task ChooseFolderAsync()
    {
        var folderPath = await _filePicker.PickSingleFolderAsync();
        if (folderPath is null) return;

        _logger.LogDebug("User selected folder '{FolderPath}' for onboarding", folderPath);
        await BuildLibraryAsync(folderPath, async progress =>
        {
            if (await _libraryFolders.AddFolderAsync(folderPath) is not { } folder)
            {
                _logger.LogWarning("Could not add onboarding folder '{FolderPath}'", folderPath);
                return (false, null);
            }

            await _libraryFolders.RescanFolderForMusicAsync(folder.Id, progress);
            return (true, null);
        });
    }

    [RelayCommand(CanExecute = nameof(CanChooseLibrary))]
    private async Task ConnectServerAsync()
    {
        if (await _uiService.ShowAddMusicServerDialogAsync() is not { } server) return;

        await BuildLibraryAsync(server.Name, async progress =>
        {
            var import = new ServerImportProgress(progress);
            string? warning;
            try
            {
                await _musicServers.SyncAsync(server.Id, import);
                warning = import.Warning;
            }
            catch (Exception ex) when (import.Ready)
            {
                _logger.LogWarning(ex, "Background sync ended early for server folder {FolderId}", server.Id);
                warning = ex switch
                {
                    MusicServerException { Error: MusicServerError.SignInFailed } =>
                        ResourceFormatter.Format(Strings.MusicServer_Error_SavedSignIn_Format, server.Name),
                    MusicServerException error => MusicServerErrors.DescribeForServer(error.Error, server.Name)
                                                  ?? Strings.MusicServer_Error_ServerError,
                    OperationCanceledException => null,
                    _ => ResourceFormatter.Format(Strings.Folders_Sync_Error_Failed, server.Name)
                };
            }
            catch
            {
                try
                {
                    await _musicServers.RemoveAsync(server.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Couldn't remove server folder {FolderId} after its first sync failed", server.Id);
                }

                throw;
            }

            return (true, warning);
        });
    }

    private void MarkLibraryReady(string? warning = null)
    {
        LibraryState = OnboardingLibraryState.Ready;
        ScanStatus = warning ?? Strings.Onboarding_LibraryReady;
    }

    private async Task BuildLibraryAsync(string source,
        Func<IProgress<ScanProgress>, Task<(bool Success, string? Warning)>> buildAsync)
    {
        LibrarySource = source;
        ScanStatus = Strings.Onboarding_BuildingLibrary;
        ScanPercentage = 0;
        IsScanProgressIndeterminate = true;
        if (CurrentStep == OnboardingStep.Library) CurrentStep++;
        LibraryState = OnboardingLibraryState.Scanning;

        var completed = false;
        var progress = new LibraryProgress(_dispatcher, report =>
        {
            if (completed) return;
            if (report.LibraryReady)
            {
                MarkLibraryReady();
                return;
            }
            ScanStatus = report.StatusText;
            ScanPercentage = report.Percentage;
            IsScanProgressIndeterminate = report.IsIndeterminate;
        });

        string? advice = null;
        try
        {
            var result = await buildAsync(progress);
            if (result.Success)
            {
                _logger.LogInformation("Onboarding library scan complete");
                MarkLibraryReady(result.Warning);
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Onboarding library scan failed");
            if (ex is MusicServerException serverError) advice = MusicServerErrors.DescribeForServer(serverError.Error, source);
        }
        finally
        {
            completed = true;
        }

        LibraryState = OnboardingLibraryState.Failed;
        ScanStatus = advice ?? Strings.Onboarding_Error;
    }

    private sealed class LibraryProgress(IDispatcherService dispatcher, Action<ScanProgress> update) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => dispatcher.TryEnqueue(() => update(value));
    }

    [RelayCommand(CanExecute = nameof(IsLibraryReady))]
    private Task FinishAsync() => UserAction.RunAsync(() =>
    {
        _applicationLifecycle.ShowMainShell();
        return Task.CompletedTask;
    }, _logger, _uiService);
}
