using Windows.Security.Credentials;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;

namespace Nagi.WinUI.Services.Implementations;

public class CredentialLockerService : ICredentialLockerService
{
    private const string Prefix = PathConfiguration.ProfileName + "/";
    private const int ELEMENT_NOT_FOUND_HRESULT = unchecked((int)0x80070490);
    private readonly ILogger<CredentialLockerService> _logger;

    private readonly PasswordVault _vault = new();

    public CredentialLockerService(ILogger<CredentialLockerService> logger) => _logger = logger;

    public bool SaveCredential(string resource, string userName, string password)
    {
        try
        {
            var credential = new PasswordCredential(Prefix + resource, userName, password);
            _vault.Add(credential);

            foreach (var previous in _vault.FindAllByResource(Prefix + resource))
                if (previous.UserName != userName) _vault.Remove(previous);

            _logger.LogDebug("Saved credential for resource {Resource}", resource);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save credential for resource {Resource}", resource);
            return false;
        }
    }

    public (string? UserName, string? Password)? RetrieveCredential(string resource)
    {
        try
        {
            var credential = _vault.FindAllByResource(Prefix + resource) is [var found, ..] ? found : null;

            if (credential != null)
            {
                credential.RetrievePassword();
                _logger.LogDebug("Retrieved credential for resource {Resource}", resource);
                return (credential.UserName, credential.Password);
            }

            _logger.LogDebug("No credential found for resource {Resource}", resource);
            return null;
        }
        catch (Exception ex) when (ex.HResult == ELEMENT_NOT_FOUND_HRESULT)
        {
            _logger.LogDebug("No credential found for resource {Resource} (HResult match)", resource);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve credential for resource {Resource}", resource);
            return null;
        }
    }

    public void ClearProfile()
    {
        try
        {
            foreach (var credential in _vault.RetrieveAll())
                if (credential.Resource.StartsWith(Prefix, StringComparison.Ordinal)) _vault.Remove(credential);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear saved sign-ins for the current profile.");
        }
    }

    public void RemoveCredential(string resource)
    {
        try
        {
            var credentials = _vault.FindAllByResource(Prefix + resource);

            foreach (var credential in credentials) _vault.Remove(credential);
            _logger.LogDebug("Removed {Count} credential(s) for resource {Resource}", credentials.Count, resource);
        }
        catch (Exception ex) when (ex.HResult == ELEMENT_NOT_FOUND_HRESULT)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "An issue occurred during removal of credential for resource {Resource}", resource);
        }
    }
}
