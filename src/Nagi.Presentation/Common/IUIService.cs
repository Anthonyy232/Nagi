using Nagi.Core.Model;

namespace Nagi.Presentation.Common;

public interface IUIService
{
    Task<PlaybackMixOptions?> ShowPlayForDialogAsync();

    Task<(int Minutes, bool FinishTrack)?> ShowSleepTimerDialogAsync();

    Task<bool> ShowConfirmationDialogAsync(string title, string content, string? primaryButtonText = null,
        string? closeButtonText = null, bool defaultToCancel = false);

    Task ShowSongInfoAsync(Song song);

    Task ShowMessageDialogAsync(string title, string message);

    Task<bool> ShowWhatsNewAsync(string version);

    Task<bool> ShowCrashReportDialogAsync(string report);

    Task<SmartPlaylist?> ShowSmartPlaylistEditorAsync(SmartPlaylist? editing = null);

    Task<NewPlaylistRequest?> ShowCreatePlaylistDialogAsync();

    Task<string?> ShowRenamePlaylistDialogAsync(string currentName);

    Task<LyricsEdit?> ShowLyricsEditorAsync(string lyrics, bool canRemove);

    Task<Folder?> ShowAddMusicServerDialogAsync();

    Task<bool> ShowMusicServerSignInDialogAsync(Guid folderId);
}
