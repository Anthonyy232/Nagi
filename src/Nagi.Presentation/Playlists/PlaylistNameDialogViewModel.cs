using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nagi.Core.Metadata;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Playlists;

public sealed partial class PlaylistNameDialogViewModel(IFilePicker filePicker, string? currentName = null) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAccept))]
    public partial string Name { get; set; } = currentName ?? string.Empty;

    [ObservableProperty] public partial string? CoverImagePath { get; set; }

    public bool IsNewPlaylist => currentName is null;

    public string Title => currentName is null
        ? Strings.PlaylistPage_CreateDialog_Title
        : ResourceFormatter.Format(Strings.PlaylistPage_RenameDialog_Title_Format, currentName);

    public string AcceptText => currentName is null
        ? Strings.PlaylistPage_CreateDialog_CreateButton
        : Strings.PlaylistPage_RenameDialog_RenameButton;

    public bool CanAccept => !string.IsNullOrWhiteSpace(Name) && (currentName is null || Name.Trim() != currentName);

    [RelayCommand]
    private async Task PickCoverImageAsync()
    {
        var file = await filePicker.PickSingleFileAsync(FileExtensions.ImageFileExtensions);
        if (!string.IsNullOrWhiteSpace(file)) CoverImagePath = file;
    }
}
