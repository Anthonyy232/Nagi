namespace Nagi.Core.Platform;

public interface IAppInfoService
{
    string GetAppName();
    string GetAppVersion();

    bool IsStoreInstall { get; }

    Task<IReadOnlyList<string>> GetAvailableLanguagesAsync();
}
