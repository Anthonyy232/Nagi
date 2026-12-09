using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public sealed class ListenBrainzAccount : IListenBrainzAccount
{
    private const string TokenResource = "Nagi/ListenBrainz";
    private const string TokenUserName = "token";

    private readonly SettingsService _settingsService;
    private readonly ICredentialLockerService _credentials;
    private readonly ILogger<ListenBrainzAccount> _logger;
    private readonly TimeProvider _timeProvider;

    public ListenBrainzAccount(SettingsService settingsService, ICredentialLockerService credentials,
        ILogger<ListenBrainzAccount> logger, TimeProvider? timeProvider = null)
    {
        _settingsService = settingsService;
        _credentials = credentials;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event Action? Changed;

    public string? Token => _credentials.RetrieveCredential(TokenResource)?.Password;

    public bool Connect(string token)
    {
        if (!_credentials.SaveCredential(TokenResource, TokenUserName, token))
        {
            _logger.LogWarning("The credential store refused the sign-in for {Resource}.", TokenResource);
            return false;
        }

        Changed?.Invoke();
        if (_settingsService.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc) is null)
            _settingsService.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, _timeProvider.GetUtcNow().UtcDateTime);
        return true;
    }

    public void Disconnect()
    {
        _credentials.RemoveCredential(TokenResource);
        Changed?.Invoke();
        _settingsService.Set(ScrobblingSettings.ListenBrainzScrobbling, false);
        _settingsService.Set(ScrobblingSettings.ListenBrainzNowPlaying, false);
        _settingsService.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, null);
    }
}
