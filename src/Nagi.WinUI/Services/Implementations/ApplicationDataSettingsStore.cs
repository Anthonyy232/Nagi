using Windows.Storage;
using Nagi.Core.Platform;

namespace Nagi.WinUI.Services.Implementations;

public sealed class ApplicationDataSettingsStore : ISettingsStore
{
    public IDictionary<string, object> Values { get; } = ApplicationData.Current.LocalSettings
        .CreateContainer(PathConfiguration.ProfileName, ApplicationDataCreateDisposition.Always).Values;
}
