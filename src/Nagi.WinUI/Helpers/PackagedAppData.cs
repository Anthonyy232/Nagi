using Nagi.Core.Platform;
using Windows.Storage;

namespace Nagi.WinUI.Helpers;

internal static class PackagedAppData
{
    internal static string LocalFolderPath
    {
        get
        {
            try
            {
                return ApplicationData.Current.LocalFolder.Path;
            }
            catch (Exception)
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nagi");
            }
        }
    }

    internal static PathConfiguration CreatePathConfiguration() => new(LocalFolderPath);
}
