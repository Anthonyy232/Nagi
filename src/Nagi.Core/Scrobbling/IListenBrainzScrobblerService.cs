namespace Nagi.Core.Scrobbling;

public interface IListenBrainzScrobblerService
{
    Task<ValidateTokenResult> ValidateTokenAsync(string token, string? serverUrl);
}
