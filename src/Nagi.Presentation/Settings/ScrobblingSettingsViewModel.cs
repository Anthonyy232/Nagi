using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;
using CoreStrings = Nagi.Core.Resources.Strings;

namespace Nagi.Presentation.Settings;

public partial class ScrobblingSettingsViewModel : SettingsSectionViewModel
{
    private readonly IUIService _uiService;
    private readonly IListenBrainzScrobblerService _listenBrainzScrobblerService;
    private readonly IListenBrainzAccount _listenBrainzAccount;
    private int _listenBrainzConnectionVersion;

    public ScrobblingSettingsViewModel(
        SettingsService settingsService,
        IUIService uiService,
        IListenBrainzScrobblerService listenBrainzScrobblerService,
        IListenBrainzAccount listenBrainzAccount,
        IDispatcherService dispatcherService,
        ILogger<ScrobblingSettingsViewModel> logger)
        : base(settingsService, dispatcherService, logger)
    {
        _uiService = uiService;
        _listenBrainzScrobblerService = listenBrainzScrobblerService;
        _listenBrainzAccount = listenBrainzAccount;
        _listenBrainzAccount.Changed += OnListenBrainzAccountChanged;
    }

    [ObservableProperty] public partial string ListenBrainzUserToken { get; set; } = string.Empty;

    public bool ListenBrainzScrobblingEnabled
    {
        get => Get(ScrobblingSettings.ListenBrainzScrobbling);
        set => Set(ScrobblingSettings.ListenBrainzScrobbling, value);
    }

    public bool ListenBrainzNowPlayingEnabled
    {
        get => Get(ScrobblingSettings.ListenBrainzNowPlaying);
        set => Set(ScrobblingSettings.ListenBrainzNowPlaying, value);
    }

    [ObservableProperty] public partial string ListenBrainzServerUrl { get; set; } = string.Empty;

    partial void OnListenBrainzServerUrlChanged(string oldValue, string newValue)
    {
        ++_listenBrainzConnectionVersion;
        ListenBrainzConnectionStatus = null;
        if (ListenBrainzAccount.NormalizeBaseUrl(oldValue) != ListenBrainzAccount.NormalizeBaseUrl(newValue))
            ReadListenBrainzAccount();
    }

    [ObservableProperty] public partial string? ListenBrainzConnectionStatus { get; set; }
    [ObservableProperty] public partial bool ListenBrainzIsConnected { get; set; }

    public void Load()
    {
        if (_isDisposed) return;
        ListenBrainzServerUrl = _settingsService.Get(ScrobblingSettings.ListenBrainzServerUrl) ?? string.Empty;
        ReadListenBrainzAccount();
        ListenBrainzConnectionStatus = null;
    }

    protected override void OnDisposing() => _listenBrainzAccount.Changed -= OnListenBrainzAccountChanged;

    private void OnListenBrainzAccountChanged()
    {
        if (_dispatcherService.HasThreadAccess) ReadListenBrainzAccount();
        else _dispatcherService.TryEnqueue(ReadListenBrainzAccount);
    }

    private void ReadListenBrainzAccount()
    {
        if (_isDisposed) return;
        var connection = _listenBrainzAccount.Connection;
        ListenBrainzIsConnected = connection.HasValue;
        ListenBrainzUserToken = connection is { } saved && saved.BaseUrl == ListenBrainzAccount.NormalizeBaseUrl(ListenBrainzServerUrl)
            ? saved.Token
            : string.Empty;
    }

    [RelayCommand]
    private async Task TestListenBrainzConnectionAsync()
    {
        if (_isDisposed) return;
        var version = ++_listenBrainzConnectionVersion;
        try
        {
            var token = ListenBrainzUserToken;
            var serverUrl = ListenBrainzServerUrl;
            var result = await _listenBrainzScrobblerService.ValidateTokenAsync(token, serverUrl);
            if (_isDisposed || version != _listenBrainzConnectionVersion) return;
            if (result.IsValid && !_listenBrainzAccount.Connect(token, serverUrl))
            {
                ListenBrainzConnectionStatus = ResourceFormatter.Format(
                    Strings.SettingsPage_ListenBrainz_ConnectionFailed,
                    Strings.Generic_SignInNotSaved);
            }
            else if (result.IsValid)
            {
                ListenBrainzConnectionStatus = ResourceFormatter.Format(
                    Strings.SettingsPage_ListenBrainz_Connected,
                    result.Username);
            }
            else
            {
                ListenBrainzConnectionStatus = ResourceFormatter.Format(
                    Strings.SettingsPage_ListenBrainz_ConnectionFailed,
                    result.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ListenBrainz token validation failed");
            if (_isDisposed || version != _listenBrainzConnectionVersion) return;
            ListenBrainzConnectionStatus = ResourceFormatter.Format(
                Strings.SettingsPage_ListenBrainz_ConnectionFailed,
                CoreStrings.ListenBrainz_Unreachable);
        }
    }

    [RelayCommand]
    private async Task DisconnectListenBrainzAsync()
    {
        var confirmed = await _uiService.ShowConfirmationDialogAsync(
            Strings.SettingsPage_ListenBrainz_Disconnect_Title,
            Strings.SettingsPage_ListenBrainz_Disconnect_Content,
            Strings.Generic_Disconnect,
            defaultToCancel: true);

        if (!confirmed || _isDisposed) return;
        ++_listenBrainzConnectionVersion;

        try
        {
            _listenBrainzAccount.Disconnect();
            ListenBrainzConnectionStatus = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to disconnect ListenBrainz");
        }
    }

    partial void OnListenBrainzUserTokenChanged(string value) => ++_listenBrainzConnectionVersion;
}
