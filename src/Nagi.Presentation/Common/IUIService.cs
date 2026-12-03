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
    /// <param name="closeButtonText">The text for the cancellation button, or null to use the localized Cancel label.</param>
    /// <param name="defaultToCancel">Makes the cancellation button the default, for destructive actions.</param>
    Task<bool> ShowConfirmationDialogAsync(string title, string content, string? primaryButtonText = null,
        string? closeButtonText = null, bool defaultToCancel = false);

    Task<string?> PickSingleFolderAsync();

    /// <summary>
    ///     Opens the folder containing <paramref name="filePath" /> in the system file manager.
    /// </summary>
    Task ShowInFolderAsync(string filePath);

    Task ShowSongInfoAsync(Song song);

    /// <returns>False if no app could open it.</returns>
    Task<bool> OpenUriAsync(Uri uri);

    Task ShowMessageDialogAsync(string title, string message);

    /// <summary>
    ///     Tells the user the app crashed, shows <paramref name="report" /> for an issue report, and offers a data reset.
    /// </summary>
    /// <returns>Whether the user asked for the reset.</returns>
    Task<bool> ShowCrashReportDialogAsync(string report);

    Task<string?> PickSingleFileAsync(IEnumerable<string> fileTypes);

    Task<IReadOnlyList<string>> PickMultipleFilesAsync(IEnumerable<string> fileTypes);

    /// <summary>
    ///     Shows the smart playlist editor for a new playlist, or for <paramref name="editing" /> when given.
    /// </summary>
    Task<SmartPlaylist?> ShowSmartPlaylistEditorAsync(SmartPlaylist? editing = null);

    Task<NewPlaylistRequest?> ShowCreatePlaylistDialogAsync();

    Task<string?> ShowRenamePlaylistDialogAsync(string currentName);

    Task<LyricsEdit?> ShowLyricsEditorAsync(string lyrics, bool canRemove);

    /// <summary>
    ///     Explains how to install FFmpeg on this platform, with a recheck button that doesn't close the dialog.
    /// </summary>
    /// <returns>True if FFmpeg was detected after a recheck, false if the user cancelled.</returns>
    Task<bool> ShowFFmpegSetupDialogAsync(Func<Task<bool>> checkAction);

    /// <summary>
    ///     Asks for a music server's address and sign-in, and adds the server once it accepts them.
    /// </summary>
    /// <returns>The server's root folder, or null if the user cancelled.</returns>
    Task<Folder?> ShowAddMusicServerDialogAsync();

    /// <summary>
    ///     Asks for the password or API key of the server with root folder <paramref name="folderId" />, and saves
    ///     it once the server accepts it.
    /// </summary>
    Task<bool> ShowMusicServerSignInDialogAsync(Guid folderId);
}
