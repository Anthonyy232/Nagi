using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using NSubstitute;

namespace Nagi.Core.Tests.Utils;

public static class TestSettings
{
    public static SettingsService Create(IDictionary<string, object>? values = null)
    {
        var store = Substitute.For<ISettingsStore>();
        store.Values.Returns(values ?? new Dictionary<string, object>());
        return new SettingsService(store, CoreServiceRegistration.Settings, NullLogger<SettingsService>.Instance);
    }

    public static ListenBrainzAccount ListenBrainzAccount(SettingsService settings,
        ICredentialLockerService? credentials = null, TimeProvider? time = null) =>
        new(settings, credentials ?? ListenBrainzCredentials(), NullLogger<ListenBrainzAccount>.Instance, time);

    public static ICredentialLockerService ListenBrainzCredentials()
    {
        var credentials = Substitute.For<ICredentialLockerService>();
        (string?, string?)? saved = null;
        credentials.RetrieveCredential("ListenBrainz").Returns(_ => saved);
        credentials.SaveCredential("ListenBrainz", Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            saved = (call.ArgAt<string>(1), call.ArgAt<string>(2));
            return true;
        });
        credentials.When(store => store.RemoveCredential("ListenBrainz")).Do(_ => saved = null);
        return credentials;
    }

    public static void EnableOnly(this SettingsService settings, Setting<List<ServiceProviderSetting>> providers,
        params string[] ids) =>
        settings.Set(providers, providers.Default
            .OrderBy(provider => Array.IndexOf(ids, provider.Id) is var index and >= 0 ? index : ids.Length)
            .Select(provider => provider with { IsEnabled = ids.Contains(provider.Id) })
            .ToList());
}
