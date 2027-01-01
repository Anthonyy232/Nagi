using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;
using CoreStrings = Nagi.Core.Resources.Strings;

namespace Nagi.Presentation.Settings;

public partial class ScrobblingSettingsViewModel : SettingsSectionViewModel
{
    private readonly IUIService _uiService;
    private readonly ILastFmAccount _lastFm;
    private readonly IExternalLauncher _launcher;
    private readonly IListenBrainzScrobblerService _listenBrainzScrobblerService;
    private readonly IListenBrainzAccount _listenBrainzAccount;
    private int _listenBrainzConnectionVersion;

    public ScrobblingSettingsViewModel(
        SettingsService settingsService,
        IUIService uiService,
        ILastFmAccount lastFm,
        IExternalLauncher launcher,
        IListenBrainzScrobblerService listenBrainzScrobblerService,
        IListenBrainzAccount listenBrainzAccount,
        IDispatcherService dispatcherService,
        ILogger<ScrobblingSettingsViewModel> logger)
        : base(settingsService, dispatcherService, logger)
    {
        _uiService = uiService;
        _lastFm = lastFm;
        _lastFm.Changed += OnLastFmChanged;
        _launcher = launcher;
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
        LastFmUserName = _lastFm.UserName;
        ListenBrainzServerUrl = _settingsService.Get(ScrobblingSettings.ListenBrainzServerUrl) ?? string.Empty;
        ReadListenBrainzAccount();
        ListenBrainzConnectionStatus = null;
    }

    protected override void OnDisposing()
    {
        ConnectLastFmCommand.Cancel();
        _lastFm.Changed -= OnLastFmChanged;
        _listenBrainzAccount.Changed -= OnListenBrainzAccountChanged;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastFmIsConnected))]
    public partial string? LastFmUserName { get; private set; }

    public bool LastFmIsConnected => LastFmUserName is not null;

    public bool LastFmScrobblingEnabled
    {
        get => Get(ScrobblingSettings.LastFmEnabledSinceUtc).HasValue;
        set
        {
            if (value != LastFmScrobblingEnabled)
                Set(ScrobblingSettings.LastFmEnabledSinceUtc, value ? DateTime.UtcNow : null);
        }
    }

    public bool LastFmNowPlayingEnabled
    {
        get => Get(ScrobblingSettings.LastFmNowPlaying);
        set => Set(ScrobblingSettings.LastFmNowPlaying, value);
    }

    private void OnLastFmChanged()
    {
        void Refresh() => LastFmUserName = _lastFm.UserName;
        if (_dispatcherService.HasThreadAccess) Refresh();
        else _dispatcherService.TryEnqueue(Refresh);
    }

    [RelayCommand]
    private async Task ConnectLastFmAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _lastFm.SignInAsync(ApproveAsync, cancellationToken);
            if (_isDisposed || result is LastFmSignInResult.Cancelled or LastFmSignInResult.Connected) return;
            await _uiService.ShowMessageDialogAsync(Strings.LastFm_SignIn,
                result == LastFmSignInResult.NotSaved ? Strings.Generic_SignInNotSaved : Strings.LastFm_Failed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }

        async Task<bool> ApproveAsync(Uri page)
        {
            if (!await _launcher.OpenUriAsync(page))
            {
                if (!_isDisposed) await _uiService.ShowMessageDialogAsync(Strings.LastFm_SignIn, Strings.LastFm_Failed);
                return false;
            }
            return !_isDisposed && await _uiService.ShowConfirmationDialogAsync(Strings.LastFm_SignIn,
                Strings.LastFm_Approve, Strings.LastFm_Continue);
        }
    }

    [RelayCommand]
    private async Task DisconnectLastFmAsync()
    {
        if (!await _uiService.ShowConfirmationDialogAsync(Strings.LastFm_Disconnect,
                Strings.LastFm_DisconnectDetails, Strings.Generic_Disconnect, defaultToCancel: true) || _isDisposed)
            return;

        _lastFm.Disconnect();
    }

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
