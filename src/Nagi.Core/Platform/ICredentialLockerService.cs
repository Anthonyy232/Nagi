namespace Nagi.Core.Platform;

public interface ICredentialLockerService
{
    bool SaveCredential(string resource, string userName, string password);

    (string? UserName, string? Password)? RetrieveCredential(string resource);

    void RemoveCredential(string resource);

    void ClearProfile();
}
