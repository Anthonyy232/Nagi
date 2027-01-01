namespace Nagi.Presentation.Common;

public interface IFilePicker
{
    Task<string?> PickSingleFolderAsync();

    Task<string?> PickSingleFileAsync(IEnumerable<string> fileTypes);

    Task<IReadOnlyList<string>> PickMultipleFilesAsync(IEnumerable<string> fileTypes);
}
