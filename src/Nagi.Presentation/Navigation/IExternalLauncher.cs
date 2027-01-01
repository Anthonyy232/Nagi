namespace Nagi.Presentation.Navigation;

public interface IExternalLauncher
{
    Task ShowInFolderAsync(string filePath);

    Task OpenUriAsync(Uri uri);
}
