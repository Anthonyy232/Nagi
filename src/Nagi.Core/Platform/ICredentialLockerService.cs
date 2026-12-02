namespace Nagi.Core.Platform;

/// <summary>
///     Stores secrets in the operating system's credential store, such as the Windows Credential Manager.
/// </summary>
public interface ICredentialLockerService
{
    /// <summary>
    ///     Overwrites any credential already saved for <paramref name="resource" />.
    /// </summary>
    /// <returns>False if the credential store refused it, for example because it is full.</returns>
    bool SaveCredential(string resource, string userName, string password);

    (string? UserName, string? Password)? RetrieveCredential(string resource);

    /// <summary>
    ///     Does nothing if no credential is saved for <paramref name="resource" />.
    /// </summary>
    void RemoveCredential(string resource);
}
