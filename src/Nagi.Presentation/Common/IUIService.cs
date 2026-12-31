using Nagi.Core.Model;

namespace Nagi.Presentation.Common;

public interface IUIService
{
    Task<PlaybackMixOptions?> ShowPlayForDialogAsync();
    Task<(int Minutes, bool FinishTrack)?> ShowSleepTimerDialogAsync();
    Task<bool> ShowConfirmationDialogAsync(string title, string content, string? primaryButtonText = null,
        string? closeButtonText = null, bool defaultToCancel = false);

    Task<string?> PickSingleFolderAsync();

    Task ShowInFolderAsync(string filePath);

    Task ShowSongInfoAsync(Song song);

    Task<bool> OpenUriAsync(Uri uri);

    Task ShowMessageDialogAsync(string title, string message);

    Task<bool> ShowWhatsNewAsync(string version);

    Task<bool> ShowCrashReportDialogAsync(string report);

    Task<string?> PickSingleFileAsync(IEnumerable<string> fileTypes);

    Task<IReadOnlyList<string>> PickMultipleFilesAsync(IEnumerable<string> fileTypes);

    Task<SmartPlaylist?> ShowSmartPlaylistEditorAsync(SmartPlaylist? editing = null);

    Task<NewPlaylistRequest?> ShowCreatePlaylistDialogAsync();

    Task<string?> ShowRenamePlaylistDialogAsync(string currentName);

    Task<LyricsEdit?> ShowLyricsEditorAsync(string lyrics, bool canRemove);

    Task<bool> ShowFFmpegSetupDialogAsync(Func<Task<bool>> checkAction);

    Task<Folder?> ShowAddMusicServerDialogAsync();

    Task<bool> ShowMusicServerSignInDialogAsync(Guid folderId);
}
