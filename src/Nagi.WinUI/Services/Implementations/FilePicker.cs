using Microsoft.Extensions.Logging;
using Microsoft.Windows.Storage.Pickers;
using Nagi.Presentation.Common;

namespace Nagi.WinUI.Services.Implementations;

internal sealed class FilePicker(MainWindow window, ILogger<FilePicker> logger) : IFilePicker
{
    public async Task<string?> PickSingleFolderAsync()
    {
        try
        {
            var selectedFolder = await new FolderPicker(window.AppWindow.Id).PickSingleFolderAsync();
            return selectedFolder?.Path;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to show the folder picker");
            return null;
        }
    }

    public async Task<string?> PickSingleFileAsync(IEnumerable<string> fileTypes)
    {
        try
        {
            var file = await CreateFilePicker(fileTypes).PickSingleFileAsync();
            return file?.Path;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to show the file picker");
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> PickMultipleFilesAsync(IEnumerable<string> fileTypes)
    {
        try
        {
            var files = await CreateFilePicker(fileTypes).PickMultipleFilesAsync();
            return files.Select(f => f.Path).ToList();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to show the file picker");
            return [];
        }
    }

    private FileOpenPicker CreateFilePicker(IEnumerable<string> fileTypes)
    {
        var filePicker = new FileOpenPicker(window.AppWindow.Id);
        foreach (var ext in fileTypes) filePicker.FileTypeFilter.Add(ext);
        return filePicker;
    }
}
