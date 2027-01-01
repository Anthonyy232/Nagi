using System.Globalization;
using Windows.ApplicationModel;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Threading;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.WinUI.Services.Implementations;

internal sealed class AppPackage(ILogger<AppPackage> logger) : IAppPackage, IDisposable
{
    private readonly SemaphoreSlim _languageCacheLock = new(1, 1);
    private IReadOnlyList<string>? _cachedAvailableLanguages;

    public static AppIdentity GetIdentity()
    {
        var package = Package.Current;
        var version = package.Id.Version;
        return new AppIdentity(package.DisplayName, $"{version.Major}.{version.Minor}.{version.Build}");
    }

    public SupportLink? StoreReview => Package.Current.SignatureKind == PackageSignatureKind.Store
        ? new SupportLink(new Uri("ms-windows-store://review/?ProductId=9P1V1PPML3QT"),
            Strings.SupportPrompt_Message_Store, Strings.SupportPrompt_Action_Store)
        : null;

    public async Task<IReadOnlyList<string>> GetAvailableLanguagesAsync()
    {
        if (_cachedAvailableLanguages != null)
            return _cachedAvailableLanguages;

        await _languageCacheLock.WaitAsync();
        try
        {
            if (_cachedAvailableLanguages != null)
                return _cachedAvailableLanguages;

            // ManifestLanguages misses the .resx satellites. MSIX blocks Win32 enumeration of WindowsApps,
            // so use StorageFolder to find the locale folders.
            var satelliteName = typeof(Strings).Assembly.GetName().Name + ".resources.dll";
            var results = new List<string>();

            foreach (var folder in await Package.Current.InstalledLocation.GetFoldersAsync())
            {
                try { _ = CultureInfo.GetCultureInfo(folder.Name); }
                catch (CultureNotFoundException) { continue; }

                if (await folder.TryGetItemAsync(satelliteName) != null)
                    results.Add(folder.Name);
            }

            logger.LogDebug("Found {Count} UI languages in the package", results.Count);
            _cachedAvailableLanguages = results;
            return _cachedAvailableLanguages;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to enumerate available languages from package.");
            return Array.Empty<string>();
        }
        finally
        {
            _languageCacheLock.Release();
        }
    }

    public void Dispose() => _languageCacheLock.DisposeWhenIdle();
}
