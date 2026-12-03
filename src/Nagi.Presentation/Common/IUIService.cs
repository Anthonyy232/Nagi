using Nagi.Core.Model;

namespace Nagi.Presentation.Common;

/// <summary>
///     Dialogs, pickers and shell actions. Implementations don't throw: when the platform can't show a dialog or
///     picker, the call returns what a cancel would, and the failure is logged.
/// </summary>
public interface IUIService
{
    Task<PlaybackMixOptions?> ShowPlayForDialogAsync();
    Task<(int Minutes, bool FinishTrack)?> ShowSleepTimerDialogAsync();
    /// <param name="closeButtonText">Null for the localised Cancel.</param>
    /// <param name="defaultToCancel">For destructive actions.</param>
    Task<bool> ShowConfirmationDialogAsync(string title, string content, string? primaryButtonText = null,
        string? closeButtonText = null, bool defaultToCancel = false);

    Task<string?> PickSingleFolderAsync();

    Task ShowInFolderAsync(string filePath);

    Task ShowSongInfoAsync(Song song);

    /// <returns>False if no app could open it.</returns>
    Task<bool> OpenUriAsync(Uri uri);

    Task ShowMessageDialogAsync(string title, string message);

    /// <returns>Whether the user asked for the reset.</returns>
    Task<bool> ShowCrashReportDialogAsync(string report);

    Task<string?> PickSingleFileAsync(IEnumerable<string> fileTypes);

    Task<IReadOnlyList<string>> PickMultipleFilesAsync(IEnumerable<string> fileTypes);

    Task<SmartPlaylist?> ShowSmartPlaylistEditorAsync(SmartPlaylist? editing = null);

    Task<NewPlaylistRequest?> ShowCreatePlaylistDialogAsync();

    Task<string?> ShowRenamePlaylistDialogAsync(string currentName);

    Task<LyricsEdit?> ShowLyricsEditorAsync(string lyrics, bool canRemove);

    /// <returns>True once a recheck finds FFmpeg; false if cancelled.</returns>
    Task<bool> ShowFFmpegSetupDialogAsync(Func<Task<bool>> checkAction);

    /// <returns>The server's root folder, or null if the user cancelled.</returns>
    Task<Folder?> ShowAddMusicServerDialogAsync();

    Task<bool> ShowMusicServerSignInDialogAsync(Guid folderId);
}
