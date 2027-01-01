using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Backup;
using Nagi.Core.Platform;
using Nagi.Core.Playlists;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Shell;

namespace Nagi.Presentation.Settings;

public partial class DataManagementSettingsViewModel : ObservableObject
{
    private static readonly string[] BackupFileTypes = [".zip"];
    private readonly IUIService _uiService;
    private readonly IFilePicker _filePicker;
    private readonly IPlaylistExportService _playlistExportService;
    private readonly IBackupRestoreService _backupRestoreService;
    private readonly IApplicationLifecycle _applicationLifecycle;
    private readonly IAppDataReset _appDataReset;
    private readonly PreviousLibrary? _previousLibrary;
    private readonly ILogger<DataManagementSettingsViewModel> _logger;

    public DataManagementSettingsViewModel(
        IUIService uiService,
        IFilePicker filePicker,
        IPlaylistExportService playlistExportService,
        IBackupRestoreService backupRestoreService,
        IApplicationLifecycle applicationLifecycle,
        IAppDataReset appDataReset,
        IPathConfiguration paths,
        ILogger<DataManagementSettingsViewModel> logger)
    {
        _uiService = uiService;
        _filePicker = filePicker;
        _playlistExportService = playlistExportService;
        _backupRestoreService = backupRestoreService;
        _applicationLifecycle = applicationLifecycle;
        _appDataReset = appDataReset;
        _previousLibrary = PreviousLibrary.Find(paths);
        _logger = logger;
    }

    [RelayCommand]
    private async Task ResetApplicationDataAsync()
    {
        var confirmed = await _uiService.ShowConfirmationDialogAsync(
            Strings.Settings_Reset_Title,
            Strings.Settings_Reset_Message,
            Strings.Settings_Reset_Button,
            defaultToCancel: true);

        if (!confirmed) return;

        await _appDataReset.ResetAsync();
        _logger.LogInformation("Application data reset. Restarting.");
        _applicationLifecycle.Restart();
    }

    public bool HasPreviousLibrary => _previousLibrary is not null;

    [RelayCommand(CanExecute = nameof(HasPreviousLibrary))]
    private Task ExportPreviousLibraryAsync() => UserAction.RunAsync(async () =>
    {
        var folder = await _filePicker.PickSingleFolderAsync();
        if (folder is null) return;

        var output = await _previousLibrary!.ExportAsync(folder);
        await _uiService.ShowMessageDialogAsync(Strings.Onboarding_RecoveryTitle,
            ResourceFormatter.Format(Strings.Onboarding_RecoverySaved, output));
    }, _logger, _uiService, failureMessage: Strings.Onboarding_RecoveryFailed);

    [RelayCommand]
    private async Task ExportAllPlaylistsAsync()
    {
        var folderPath = await _filePicker.PickSingleFolderAsync();
        if (folderPath is null) return;

        var result = await _playlistExportService.ExportAllPlaylistsAsync(folderPath);

        if (result.Success)
        {
            await _uiService.ShowMessageDialogAsync(Strings.Settings_Export_Success_Title,
                ResourceFormatter.Format(Strings.Settings_Export_Success_Message, result.PlaylistsExported, result.TotalSongs, folderPath));
        }
        else
        {
            await _uiService.ShowMessageDialogAsync(Strings.Settings_Export_Failed_Title, result.ErrorMessage ?? Strings.Settings_Export_Failed_Message);
        }
    }

    [RelayCommand]
    private async Task ImportMultiplePlaylistsAsync()
    {
        var filePaths = await _filePicker.PickMultipleFilesAsync([".m3u", ".m3u8"]);
        if (filePaths.Count == 0) return;

        var result = await _playlistExportService.ImportMultiplePlaylistsAsync(filePaths);

        var imported = result.PlaylistsImported > 0;
        var title = imported ? Strings.Settings_Import_Success_Title : Strings.Settings_Import_FailedTotal_Title;
        var message = imported
            ? ResourceFormatter.Format(Strings.Settings_Import_Success_Message, result.PlaylistsImported, result.TotalMatchedSongs)
            : Strings.Settings_Import_FailedTotal_Message;
        if (result.TotalUnmatchedSongs > 0)
        {
            message += ResourceFormatter.Format(Strings.Settings_Import_Unmatched_Message, result.TotalUnmatchedSongs);
        }
        if (imported && result.FailedFileCount > 0)
        {
            message += ResourceFormatter.Format(Strings.Settings_Import_FailedFiles_Message, result.FailedFileCount);
        }
        await _uiService.ShowMessageDialogAsync(title, message);
    }

    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        var folderPath = await _filePicker.PickSingleFolderAsync();
        if (folderPath is null) return;

        var result = await _backupRestoreService.CreateBackupAsync(folderPath);

        if (result.Success)
        {
            await _uiService.ShowMessageDialogAsync(
                Strings.Settings_Backup_Success_Title,
                ResourceFormatter.Format(Strings.Settings_Backup_Success_Message, result.BackupSizeMB, result.BackupFilePath));
        }
        else
        {
            await _uiService.ShowMessageDialogAsync(
                Strings.Settings_Backup_Failed_Title,
                Strings.Settings_Backup_Failed_Message);
        }
    }

    [RelayCommand]
    private async Task RestoreFromBackupAsync()
    {
        var backupFilePath = await _filePicker.PickSingleFileAsync(BackupFileTypes);
        if (string.IsNullOrEmpty(backupFilePath)) return;

        var isValid = await _backupRestoreService.ValidateBackupAsync(backupFilePath);
        if (!isValid)
        {
            await _uiService.ShowMessageDialogAsync(
                Strings.Settings_Restore_Invalid_Title,
                Strings.Settings_Restore_Invalid_Message);
            return;
        }

        var confirmed = await _uiService.ShowConfirmationDialogAsync(
            Strings.Settings_Restore_Confirm_Title,
            Strings.Settings_Restore_Confirm_Message,
            Strings.Settings_Restore_Confirm_Button,
            defaultToCancel: true);

        if (!confirmed) return;

        var result = await _backupRestoreService.RestoreFromBackupAsync(backupFilePath);

        if (result.Success)
        {
            await _uiService.ShowMessageDialogAsync(
                Strings.Settings_Restore_Success_Title,
                Strings.Settings_Restore_Success_Message);
            _applicationLifecycle.Restart();
        }
        else
        {
            await _uiService.ShowMessageDialogAsync(
                Strings.Settings_Restore_Failed_Title,
                result.ErrorMessage ?? Strings.Settings_Restore_Failed_Message);
        }
    }
}
