using Windows.Storage;
using Windows.System;
using Microsoft.Extensions.Logging;
using Nagi.Presentation.Navigation;

namespace Nagi.WinUI.Services.Implementations;

internal sealed class ExternalLauncher(ILogger<ExternalLauncher> logger) : IExternalLauncher
{
    public async Task ShowInFolderAsync(string filePath)
    {
        if (!File.Exists(filePath)) return;

        var folderPath = Path.GetDirectoryName(filePath);
        if (folderPath is null) return;

        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(folderPath);
            await Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to open folder {FolderPath}", folderPath);
        }
    }

    public async Task OpenUriAsync(Uri uri)
    {
        try
        {
            await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to open {Uri}", uri);
        }
    }
}
