namespace Nagi.Core.Platform;

public static class RetiredCredentials
{
    public static void RemoveLastFmSessionFromEarlierVersions(this ICredentialLockerService credentials) =>
        credentials.RemoveCredential("Nagi/LastFm");
}
