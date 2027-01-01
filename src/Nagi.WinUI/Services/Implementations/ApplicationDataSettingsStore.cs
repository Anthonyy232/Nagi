using Windows.Storage;
using Nagi.Core.Platform;

namespace Nagi.WinUI.Services.Implementations;

public sealed class ApplicationDataSettingsStore : ISettingsStore
{
    private const string LastSeenVersionKey = PathConfiguration.ProfileName + ".LastSeenVersion";

    public string? LastSeenVersion
    {
        get => ApplicationData.Current.LocalSettings.Values.TryGetValue(LastSeenVersionKey, out var value)
            ? value as string
            : null;
        set => ApplicationData.Current.LocalSettings.Values[LastSeenVersionKey] = value;
    }

    public IDictionary<string, object> Values { get; } = ApplicationData.Current.LocalSettings
        .CreateContainer(PathConfiguration.ProfileName, ApplicationDataCreateDisposition.Always).Values;
}
