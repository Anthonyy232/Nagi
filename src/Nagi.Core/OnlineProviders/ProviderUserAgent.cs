using Nagi.Core.Platform;

namespace Nagi.Core.OnlineProviders;

internal static class ProviderUserAgent
{
    public static string For(string appVersion) => $"Nagi/{appVersion} (+{AppLinks.Repository})";
}
