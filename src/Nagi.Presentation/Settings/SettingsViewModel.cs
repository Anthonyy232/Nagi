using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Presence;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Player;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Shell;
using CoreStrings = Nagi.Core.Resources.Strings;

namespace Nagi.Presentation.Settings;

/// <summary>
///     Owns the player and startup behavior settings directly and
///     exposes the self-contained sections (<see cref="Appearance" />, <see cref="Audio" />,
///     <see cref="Library" />, <see cref="Scrobbling" />, <see cref="Romanization" />) as child view
///     models, loading and disposing them together, plus <see cref="DataManagement" />, which has nothing to load or dispose.
/// </summary>
public partial class SettingsViewModel : SettingsSectionViewModel
{
    private readonly IAppInfoService _appInfoService;
    private readonly IAutoLaunchService _autoLaunchService;
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    private bool _isLoaded;

    public SettingsViewModel(
        SettingsService settingsService,
        IAppInfoService appInfoService,
        IAutoLaunchService autoLaunchService,
        IDispatcherService dispatcherService,
        AppearanceSettingsViewModel appearance,
        AudioSettingsViewModel audio,
        LibrarySettingsViewModel library,
        ScrobblingSettingsViewModel scrobbling,
        RomanizationPacksSettingsViewModel romanizationPacks,
        DataManagementSettingsViewModel dataManagement,
        ILogger<SettingsViewModel> logger,
        TimeProvider? timeProvider = null)
        : base(settingsService, dispatcherService, logger)
    {
        _appInfoService = appInfoService;
        _autoLaunchService = autoLaunchService;
        Appearance = appearance;
        Audio = audio;
        Library = library;
        Scrobbling = scrobbling;
        Romanization = romanizationPacks;
        DataManagement = dataManagement;
        PlayerButtons = new ReorderableToggleList<PlayerButtonSetting>(
            buttons => Set(PlayerSettings.PlayerButtons, buttons.ToList(), nameof(PlayerButtons)), dispatcherService,
            timeProvider);
    }

    public AppearanceSettingsViewModel Appearance { get; }
    public AudioSettingsViewModel Audio { get; }
    public LibrarySettingsViewModel Library { get; }
    public ScrobblingSettingsViewModel Scrobbling { get; }
    public RomanizationPacksSettingsViewModel Romanization { get; }
    public DataManagementSettingsViewModel DataManagement { get; }

    public bool IsPlayerAnimationEnabled
    {
        get => Get(PlayerSettings.PlayerAnimation);
        set => Set(PlayerSettings.PlayerAnimation, value);
    }

    public bool IsRestorePlaybackStateEnabled
    {
        get => Get(PlaybackSettings.RestorePlaybackState);
        set => Set(PlaybackSettings.RestorePlaybackState, value);
    }

    public bool IsStartMinimizedEnabled
    {
        get => Get(ShellSettings.StartMinimized);
        set => Set(ShellSettings.StartMinimized, value);
    }

    public bool IsHideToTrayEnabled
    {
        get => Get(ShellSettings.HideToTray);
        set => Set(ShellSettings.HideToTray, value);
    }

    public bool IsMinimizeToMiniPlayerEnabled
    {
        get => Get(ShellSettings.MinimizeToMiniPlayer);
        set => Set(ShellSettings.MinimizeToMiniPlayer, value);
    }

    public bool IsShowCoverArtInTrayFlyoutEnabled
    {
        get => Get(PlayerSettings.ShowCoverArtInTrayFlyout);
        set => Set(PlayerSettings.ShowCoverArtInTrayFlyout, value);
    }

    public bool IsDiscordRichPresenceEnabled
    {
        get => Get(PresenceSettings.DiscordRichPresence);
        set => Set(PresenceSettings.DiscordRichPresence, value);
    }

    public bool IsDiscordHideWhenPausedEnabled
    {
        get => Get(PresenceSettings.DiscordHideWhenPaused);
        set => Set(PresenceSettings.DiscordHideWhenPaused, value);
    }

    public string DiscordDetailsFormat
    {
        get => Get(PresenceSettings.DiscordDetailsFormat);
        set => Set(PresenceSettings.DiscordDetailsFormat, value);
    }

    public string DiscordStateFormat
    {
        get => Get(PresenceSettings.DiscordStateFormat);
        set => Set(PresenceSettings.DiscordStateFormat, value);
    }

    public static string DiscordDetailsFormatPlaceholder => PresenceSettings.TitleField;
    public static string DiscordStateFormatPlaceholder =>
        ResourceFormatter.Format(CoreStrings.Presence_ByArtist, PresenceSettings.ArtistField);

    public static string DiscordStatusTextDescription => ResourceFormatter.Format(Strings.SettingsPage_DiscordStatusText_Description,
        PresenceSettings.TitleField, PresenceSettings.ArtistField, PresenceSettings.AlbumField);

    // Launching at sign-in is the operating system's state, read when the page loads.
    [ObservableProperty] public partial bool IsAutoLaunchEnabled { get; set; }
    [ObservableProperty] public partial bool IsUpdatingAutoLaunch { get; set; }

    public ReorderableToggleList<PlayerButtonSetting> PlayerButtons { get; }

    public string ApplicationVersion => _appInfoService.GetAppVersion();

    protected override void OnDisposing()
    {
        PlayerButtons.Dispose();
        Appearance.Dispose();
        Audio.Dispose();
        Library.Dispose();
        Scrobbling.Dispose();
        Romanization.Dispose();
    }

    /// <summary>
    ///     Loads the settings page: the saved settings, then the current audio devices, with the romanization packs
    ///     loading in the background.
    /// </summary>
    public async Task OpenAsync()
    {
        await LoadSettingsAsync();
        await Audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null);
        _ = Romanization.LoadRomanizationPacksAsync();
    }

    /// <summary>
    ///     Loads what the settings store doesn't hold directly: the editable lists, the equalizer, the accounts and
    ///     launching at sign-in. The view models are singletons, so this loads once per app session.
    /// </summary>
    public async Task LoadSettingsAsync()
    {
        if (_isDisposed || _isLoaded) return;

        await _loadLock.WaitAsync();
        try
        {
            if (_isDisposed || _isLoaded) return;

            var autoLaunchTask = _autoLaunchService.IsEnabledAsync();
            var scrobblingLoadTask = Scrobbling.LoadAsync();
            var audioLoadTask = Audio.LoadAsync();
            Appearance.Load();
            Library.Load();
            PlayerButtons.Load(_settingsService.Get(PlayerSettings.PlayerButtons));

            await Task.WhenAll(autoLaunchTask, scrobblingLoadTask, audioLoadTask);
            if (_isDisposed) return;

            ApplyWithoutSaving(() => IsAutoLaunchEnabled = autoLaunchTask.Result);
            _isLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load settings.");
        }
        finally
        {
            _loadLock.Release();
        }
    }

    [RelayCommand]
    private void ResetPlayerButtons() => PlayerButtons.Reset(PlayerSettings.PlayerButtons.Default);

    internal Task PendingSettingsSaves => Task.WhenAll(
        Appearance.PendingSettingsSaves,
        Audio.PendingSettingsSaves,
        Library.PendingSettingsSaves,
        PlayerButtons.PendingSave);

    async partial void OnIsAutoLaunchEnabledChanged(bool value)
    {
        if (_isInitializing || _isDisposed || IsUpdatingAutoLaunch) return;
        IsUpdatingAutoLaunch = true;
        try
        {
            await _autoLaunchService.SetEnabledAsync(value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to change startup setting.");
        }

        var enabled = await _autoLaunchService.IsEnabledAsync();
        if (!_isDisposed) IsAutoLaunchEnabled = enabled;
        IsUpdatingAutoLaunch = false;
    }
}
