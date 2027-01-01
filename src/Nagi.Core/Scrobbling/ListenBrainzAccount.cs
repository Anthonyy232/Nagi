using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public sealed class ListenBrainzAccount : IListenBrainzAccount
{
    private const string TokenResource = "ListenBrainz";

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

    public ListenBrainzConnection? Connection
    {
        get
        {
            var baseUrl = NormalizeBaseUrl(_settingsService.Get(ScrobblingSettings.ListenBrainzServerUrl));
            return baseUrl is null ? null : ReadConnection(baseUrl);
        }
    }

    private ListenBrainzConnection? ReadConnection(string baseUrl) =>
        ScrobblingCredential.Read(_credentials, TokenResource) is { } saved && saved.Identity == baseUrl
            ? new ListenBrainzConnection(baseUrl, saved.Secret, saved.SinceUtc)
            : null;

    public static string? NormalizeBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "https://api.listenbrainz.org";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            return null;
        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
    }

    public bool Connect(string token, string? serverUrl = null)
    {
        if (NormalizeBaseUrl(serverUrl) is not { } baseUrl || string.IsNullOrWhiteSpace(token)) return false;
        var since = ReadConnection(baseUrl)?.SinceUtc ?? _timeProvider.GetUtcNow().UtcDateTime;
        var credential = new ScrobblingCredential(baseUrl, token, since);
        if (!credential.Save(_credentials, TokenResource))
        {
            _logger.LogWarning("The credential store refused the sign-in for {Resource}.", TokenResource);
            return false;
        }

        _settingsService.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, since);
        _settingsService.Set(ScrobblingSettings.ListenBrainzServerUrl,
            string.IsNullOrWhiteSpace(serverUrl) ? null : serverUrl.Trim());
        Changed?.Invoke();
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
