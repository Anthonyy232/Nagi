using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Backup;
using Nagi.Core.Library;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Core.MusicServers;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Settings;
using Nagi.Presentation.Shell;
using Nagi.Presentation.Tests.Utils;
using Nagi.Presentation.Theme;
using NSubstitute;
using Xunit;
using CoreStrings = Nagi.Core.Resources.Strings;

namespace Nagi.Presentation.Tests.Settings;

public class SettingsViewModelTests : IDisposable
{
    private readonly ILastFmAccount _lastFm = Substitute.For<ILastFmAccount>();
    private readonly IExternalLauncher _launcher = Substitute.For<IExternalLauncher>();
    private readonly ICredentialLockerService _credentials = TestSettings.CredentialLocker("ListenBrainz");
    private readonly SettingsService _settings;
    private readonly ListenBrainzAccount _listenBrainzAccount;
    private readonly IAppDataReset _appDataReset = Substitute.For<IAppDataReset>();
    private readonly IEqualizerService _equalizer = Substitute.For<IEqualizerService>();
    private readonly IAudioPlayer _audioPlayer = Substitute.For<IAudioPlayer>();
    private readonly IAppPackage _package = Substitute.For<IAppPackage>();
    private readonly IUIService _ui = Substitute.For<IUIService>();
    private readonly IFilePicker _filePicker = Substitute.For<IFilePicker>();
    private readonly IApplicationLifecycle _lifecycle = Substitute.For<IApplicationLifecycle>();
    private readonly IAutoLaunchService _autoLaunch = Substitute.For<IAutoLaunchService>();
    private readonly IBackupRestoreService _backup = Substitute.For<IBackupRestoreService>();
    private readonly IPlaylistExportService _playlists = Substitute.For<IPlaylistExportService>();
    private readonly ImmediateDispatcher _dispatcher = new();
    private readonly IListenBrainzScrobblerService _listenBrainz = Substitute.For<IListenBrainzScrobblerService>();
    private readonly LibraryFakes _library = new LibraryFakes();
    private readonly IReplayGainService _replayGain = Substitute.For<IReplayGainService>();
    private readonly GlobalOperationViewModel _operation = new();
    private readonly SettingsViewModel _viewModel;
    private readonly FakeTimeProvider _timeProvider = new();

    public SettingsViewModelTests()
    {
        _settings = TestSettings.Create();
        _listenBrainzAccount = TestSettings.ListenBrainzAccount(_settings, _credentials);
        _equalizer.Presets.Returns(Array.Empty<EqualizerPreset>());
        _viewModel = new SettingsViewModel(_settings, new AppIdentity("Nagi", "3.0.0"), _autoLaunch, _dispatcher,
            new AppearanceSettingsViewModel(_settings, _ui, _package, _lifecycle, _dispatcher,
                NullLogger<AppearanceSettingsViewModel>.Instance, _timeProvider),
            new AudioSettingsViewModel(_equalizer, _audioPlayer, _settings, _ui, _replayGain, _operation, _dispatcher,
                NullLogger<AudioSettingsViewModel>.Instance, _timeProvider),
            new LibrarySettingsViewModel(_settings, _ui, _library.Folders, Substitute.For<IMusicServerService>(), _operation, _dispatcher,
                NullLogger<LibrarySettingsViewModel>.Instance, _timeProvider),
            new ScrobblingSettingsViewModel(_settings, _ui, _lastFm, _launcher, _listenBrainz, _listenBrainzAccount, _dispatcher,
                NullLogger<ScrobblingSettingsViewModel>.Instance),
            new RomanizationPacksSettingsViewModel(Substitute.For<IRomanizationPackManager>(),
                NullLogger<RomanizationPacksSettingsViewModel>.Instance),
            new DataManagementSettingsViewModel(_ui, _filePicker, _playlists,
                _backup, _lifecycle, _appDataReset, Substitute.For<IPathConfiguration>(),
                NullLogger<DataManagementSettingsViewModel>.Instance),
            NullLogger<SettingsViewModel>.Instance, _timeProvider);
    }

    public void Dispose()
    {
        _viewModel.Dispose();
    }

    [Fact]
    public void SettingProperties_WriteTheStoreAndFollowChangesMadeElsewhere()
    {
        var changed = new List<string?>();
        _viewModel.Library.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _viewModel.Library.ArtistSplitCharacters.Should().BeEmpty();

        _settings.Set(LibrarySettings.ArtistSplitCharacters, ";");
        _viewModel.Library.GenreSplitCharacters = "/";

        _viewModel.Library.ArtistSplitCharacters.Should().Be(";");
        changed.Should().Contain(nameof(LibrarySettingsViewModel.ArtistSplitCharacters));
        _settings.Get(LibrarySettings.GenreSplitCharacters).Should().Be("/");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExclusiveMode_OnlySupportedOutputsExposeAndChangeTheSavedPreference(bool supported)
    {
        _audioPlayer.SupportsExclusiveMode.Returns(supported);
        _settings.Set(PlaybackSettings.ExclusiveMode, true);

        _viewModel.Audio.SupportsExclusiveMode.Should().Be(supported);
        _viewModel.Audio.IsExclusiveModeEnabled.Should().Be(supported);
        _viewModel.Audio.IsExclusiveModeEnabled = false;

        _settings.Get(PlaybackSettings.ExclusiveMode).Should().Be(!supported);
    }

    [Fact]
    public async Task AudioOutput_MissingSavedDeviceDisplaysDefaultWithoutLosingPreference()
    {
        _audioPlayer.GetAudioOutputDevicesAsync().Returns(Array.Empty<AudioOutputDeviceInfo>());
        _settings.Set(PlaybackSettings.AudioOutputDeviceId, "disconnected-dac");

        await _viewModel.Audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null);

        _viewModel.Audio.SelectedAudioOutputDevice!.Id.Should().BeEmpty();
        _viewModel.Audio.AudioOutputDeviceMessage.Should().NotBeEmpty();
        _settings.Get(PlaybackSettings.AudioOutputDeviceId).Should().Be("disconnected-dac");
    }

    [Fact]
    public async Task AudioOutput_ReconnectedDeviceRemainsUnselectedUntilTheUserSelectsIt()
    {
        var device = new AudioOutputDeviceInfo("dac", "DAC");
        _settings.Set(PlaybackSettings.AudioOutputDeviceId, device.Id);
        _audioPlayer.AudioOutputDeviceId.Returns(string.Empty);
        _audioPlayer.GetAudioOutputDevicesAsync().Returns(new[] { device });
        _audioPlayer.SetAudioOutputDeviceAsync(device.Id).Returns(true);

        await _viewModel.Audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null);
        _viewModel.Audio.SelectedAudioOutputDevice!.Id.Should().BeEmpty();
        await _viewModel.Audio.SelectAudioOutputDeviceCommand.ExecuteAsync(device);

        await _audioPlayer.Received(1).SetAudioOutputDeviceAsync(device.Id);
    }

    [Fact]
    public async Task AudioOutput_RejectedSelectionRetainsPreviousDeviceAndPreference()
    {
        var previous = new AudioOutputDeviceInfo("speakers", "Speakers");
        _viewModel.Audio.SelectedAudioOutputDevice = previous;
        var selectionNotifications = 0;
        _viewModel.Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioSettingsViewModel.SelectedAudioOutputDevice)) selectionNotifications++;
        };

        await _viewModel.Audio.SelectAudioOutputDeviceCommand.ExecuteAsync(new AudioOutputDeviceInfo("removed", "Removed"));

        _viewModel.Audio.SelectedAudioOutputDevice.Should().Be(previous);
        selectionNotifications.Should().BeGreaterThan(0);
        _viewModel.Audio.AudioOutputDeviceMessage.Should().NotBeEmpty();
        _viewModel.Audio.IsAudioOutputBusy.Should().BeFalse();
        _settings.Get(PlaybackSettings.AudioOutputDeviceId).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AudioOutput_FailureAfterDisposalDoesNotPublishAnError(bool refresh)
    {
        var enumeration = new TaskCompletionSource<IReadOnlyList<AudioOutputDeviceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selection = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new AudioOutputDeviceInfo("dac", "DAC");
        _audioPlayer.GetAudioOutputDevicesAsync().Returns(enumeration.Task);
        _audioPlayer.SetAudioOutputDeviceAsync(device.Id).Returns(selection.Task);

        var audio = _viewModel.Audio;
        var operation = refresh
            ? audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null)
            : audio.SelectAudioOutputDeviceCommand.ExecuteAsync(device);
        operation.IsCompleted.Should().BeFalse();
        audio.Dispose();
        if (refresh) enumeration.SetException(new InvalidOperationException());
        else selection.SetException(new InvalidOperationException());
        await operation;

        audio.AudioOutputDeviceMessage.Should().BeEmpty();
        audio.SelectedAudioOutputDevice.Should().BeNull();
    }

    [Fact]
    public async Task AudioOutput_ChangedDeviceListKeepsSelectionInCurrentCollection()
    {
        _audioPlayer.AudioOutputDeviceId.Returns("dac");
        _audioPlayer.GetAudioOutputDevicesAsync().Returns(new[] { new AudioOutputDeviceInfo("dac", "DAC") });
        _settings.Set(PlaybackSettings.AudioOutputDeviceId, "dac");
        await _viewModel.Audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null);

        _audioPlayer.GetAudioOutputDevicesAsync().Returns(new[]
        {
            new AudioOutputDeviceInfo("dac", "DAC"), new AudioOutputDeviceInfo("speakers", "Speakers")
        });
        await _viewModel.Audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null);

        _viewModel.Audio.SelectedAudioOutputDevice.Should().BeSameAs(_viewModel.Audio.AudioOutputDevices.Single(d => d.Id == "dac"));
        await _audioPlayer.DidNotReceive().SetAudioOutputDeviceAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task AudioOutput_UserSelectionDuringRefreshIsAppliedWithoutRefreshOverwritingIt()
    {
        var device = new AudioOutputDeviceInfo("dac", "DAC");
        var enumeration = new TaskCompletionSource<IReadOnlyList<AudioOutputDeviceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selection = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.GetAudioOutputDevicesAsync().Returns(enumeration.Task);
        _audioPlayer.SetAudioOutputDeviceAsync(device.Id).Returns(selection.Task);
        var defaultDevice = new AudioOutputDeviceInfo(string.Empty, "Default");
        _viewModel.Audio.AudioOutputDevices = new[] { defaultDevice, device };
        _viewModel.Audio.SelectedAudioOutputDevice = defaultDevice;

        var refreshing = _viewModel.Audio.RefreshAudioOutputDevicesCommand.ExecuteAsync(null);
        var selecting = _viewModel.Audio.SelectAudioOutputDeviceCommand.ExecuteAsync(device);
        enumeration.SetResult(new[] { device });
        await refreshing.WaitAsync(TimeSpan.FromSeconds(5));
        _viewModel.Audio.SelectedAudioOutputDevice.Id.Should().BeEmpty();
        selection.SetResult(true);
        await selecting.WaitAsync(TimeSpan.FromSeconds(5));

        _viewModel.Audio.SelectedAudioOutputDevice.Should().Be(device);
        await _audioPlayer.Received(1).SetAudioOutputDeviceAsync(device.Id);
        _settings.Get(PlaybackSettings.AudioOutputDeviceId).Should().Be(device.Id);
    }

    [Fact]
    public async Task PreviousLibrary_OnlyAttemptsRecoveryAfterChoosingADestination()
    {
        var root = Directory.CreateTempSubdirectory("Nagi-SettingsTests-");
        try
        {
            var local = root.CreateSubdirectory("LocalState").FullName;
            var paths = PathConfiguration.ForLocalFolder(local);
            DataManagementSettingsViewModel CreateSettings() => new(_ui, _filePicker, _playlists,
                _backup, _lifecycle, _appDataReset, paths, NullLogger<DataManagementSettingsViewModel>.Instance);
            CreateSettings().ExportPreviousLibraryCommand.CanExecute(null).Should().BeFalse();

            File.WriteAllText(Path.Combine(local, "nagi.db"), "invalid");
            var settings = CreateSettings();
            settings.ExportPreviousLibraryCommand.CanExecute(null).Should().BeTrue();
            _filePicker.PickSingleFolderAsync().Returns((string?)null, root.FullName);
            await settings.ExportPreviousLibraryCommand.ExecuteAsync(null);
            await _ui.DidNotReceiveWithAnyArgs().ShowMessageDialogAsync(default!, default!);

            await settings.ExportPreviousLibraryCommand.ExecuteAsync(null);
            await _ui.Received().ShowMessageDialogAsync(Strings.Generic_Error, Strings.Onboarding_RecoveryFailed);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task ImportPlaylists_WhenNoSongsMatch_ReportsMissingSongs()
    {
        string[] paths = ["mix.m3u"];
        _filePicker.PickMultipleFilesAsync(Arg.Any<IEnumerable<string>>()).Returns(paths);
        _playlists.ImportMultiplePlaylistsAsync(paths).Returns(new BatchImportResult(0, 0, 12, 1));

        await _viewModel.DataManagement.ImportMultiplePlaylistsCommand.ExecuteAsync(null);

        await _ui.Received().ShowMessageDialogAsync(Strings.Settings_Import_FailedTotal_Title,
            Arg.Is<string>(message => message.Contains("12")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoreFromBackup_RestartsOnlyAfterASuccessfulRestore(bool success)
    {
        _filePicker.PickSingleFileAsync(Arg.Any<IEnumerable<string>>()).Returns("backup.zip");
        _backup.ValidateBackupAsync("backup.zip").Returns(true);
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<bool>()).Returns(true);
        _backup.RestoreFromBackupAsync("backup.zip").Returns(new RestoreResult(success));

        await _viewModel.DataManagement.RestoreFromBackupCommand.ExecuteAsync(null);

        _lifecycle.Received(success ? 1 : 0).Restart();
    }

    [Fact]
    public async Task ResetApplicationData_ResetsBeforeRestarting()
    {
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<bool>()).Returns(true);

        await _viewModel.DataManagement.ResetApplicationDataCommand.ExecuteAsync(null);

        Received.InOrder(() =>
        {
            _appDataReset.ResetAsync();
            _lifecycle.Restart();
        });
    }

    [Fact]
    public async Task Accounts_SignedOutElsewhere_ShowAsDisconnected()
    {
        _listenBrainzAccount.Connect("lb-token");
        await _viewModel.LoadSettingsAsync();
        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeTrue();

        _listenBrainzAccount.Disconnect();

        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeFalse();
        _viewModel.Scrobbling.ListenBrainzUserToken.Should().BeEmpty();
    }

    [Fact]
    public async Task ListenBrainz_OnlySuccessfulValidationActivatesTheEditedDestination()
    {
        const string custom = "https://example.test/music";
        _listenBrainzAccount.Connect("saved");
        await _viewModel.LoadSettingsAsync();
        var section = _viewModel.Scrobbling;
        section.ListenBrainzServerUrl = custom;
        section.ListenBrainzUserToken.Should().BeEmpty();
        section.ListenBrainzIsConnected.Should().BeTrue();
        _listenBrainz.ValidateTokenAsync("new", custom).Returns(
            new ValidateTokenResult(false, null, "Invalid"), new ValidateTokenResult(true, "user", null));
        section.ListenBrainzUserToken = "new";

        await section.TestListenBrainzConnectionCommand.ExecuteAsync(null);

        _settings.Get(ScrobblingSettings.ListenBrainzServerUrl).Should().BeNull();
        _listenBrainzAccount.Connection!.Value.Token.Should().Be("saved");

        await section.TestListenBrainzConnectionCommand.ExecuteAsync(null);

        _settings.Get(ScrobblingSettings.ListenBrainzServerUrl).Should().Be(custom);
        section.ListenBrainzIsConnected.Should().BeTrue();
        _listenBrainzAccount.Connection!.Value.Token.Should().Be("new");
    }

    [Fact]
    public async Task ListenBrainz_ValidTokenTheCredentialStoreRefusedIsNotConnected()
    {
        _credentials.SaveCredential(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(false);
        _listenBrainz.ValidateTokenAsync("token", string.Empty).Returns(new ValidateTokenResult(true, "user", null));
        _viewModel.Scrobbling.ListenBrainzUserToken = "token";

        await _viewModel.Scrobbling.TestListenBrainzConnectionCommand.ExecuteAsync(null);

        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeFalse();
        _viewModel.Scrobbling.ListenBrainzConnectionStatus.Should().Contain(Strings.Generic_SignInNotSaved);
        _settings.Get(ScrobblingSettings.ListenBrainzEnabledSinceUtc).Should().BeNull();
    }

    [Fact]
    public async Task ListenBrainz_ATokenThatFailsTheTest_LeavesTheSavedAccountConnected()
    {
        _listenBrainzAccount.Connect("saved");
        await _viewModel.LoadSettingsAsync();
        _listenBrainz.ValidateTokenAsync("mistyped", string.Empty).Returns(new ValidateTokenResult(false, null, "Invalid token"));
        _viewModel.Scrobbling.ListenBrainzUserToken = "mistyped";

        await _viewModel.Scrobbling.TestListenBrainzConnectionCommand.ExecuteAsync(null);

        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeTrue();
        _viewModel.Scrobbling.ListenBrainzConnectionStatus.Should().Contain("Invalid token");
    }

    [Fact]
    public async Task ListenBrainz_ATestThatCannotReachTheServer_ReportsItAndSavesNothing()
    {
        _listenBrainz.ValidateTokenAsync("token", string.Empty)
            .Returns(Task.FromException<ValidateTokenResult>(new HttpRequestException("Offline")));
        _viewModel.Scrobbling.ListenBrainzUserToken = "token";

        await _viewModel.Scrobbling.TestListenBrainzConnectionCommand.ExecuteAsync(null);

        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeFalse();
        _viewModel.Scrobbling.ListenBrainzConnectionStatus.Should().Contain(CoreStrings.ListenBrainz_Unreachable);
        _credentials.DidNotReceive().SaveCredential(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task LastFm_ReenablingSharingStartsANewQueueWithoutChangingOtherDestinations()
    {
        _lastFm.UserName.Returns("Listener");
        _settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, DateTime.UnixEpoch);
        await _viewModel.LoadSettingsAsync();
        var section = _viewModel.Scrobbling;
        section.LastFmIsConnected.Should().BeTrue();

        section.LastFmScrobblingEnabled = false;
        _settings.Get(ScrobblingSettings.LastFmEnabledSinceUtc).Should().BeNull();
        var before = DateTime.UtcNow;
        section.LastFmScrobblingEnabled = true;

        _settings.Get(ScrobblingSettings.LastFmEnabledSinceUtc).Should().BeOnOrAfter(before);
        section.LastFmNowPlayingEnabled.Should().BeFalse();
        section.ListenBrainzScrobblingEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task ListenBrainz_Disconnect_TurnsScrobblingAndNowPlayingOff()
    {
        _listenBrainzAccount.Connect("saved");
        await _viewModel.LoadSettingsAsync();
        _viewModel.Scrobbling.ListenBrainzScrobblingEnabled = true;
        _viewModel.Scrobbling.ListenBrainzNowPlayingEnabled = true;
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(true);

        await _viewModel.Scrobbling.DisconnectListenBrainzCommand.ExecuteAsync(null);

        _credentials.Received(1).RemoveCredential("ListenBrainz");
        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeFalse();
        _viewModel.Scrobbling.ListenBrainzScrobblingEnabled.Should().BeFalse();
        _viewModel.Scrobbling.ListenBrainzNowPlayingEnabled.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListenBrainz_LateValidationCannotRestoreDisconnectedOrReplacedToken(bool disconnect)
    {
        var validation = new TaskCompletionSource<ValidateTokenResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _listenBrainz.ValidateTokenAsync("old", string.Empty).Returns(validation.Task);
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(true);
        _viewModel.Scrobbling.ListenBrainzUserToken = "old";
        var checking = _viewModel.Scrobbling.TestListenBrainzConnectionCommand.ExecuteAsync(null);
        if (disconnect) await _viewModel.Scrobbling.DisconnectListenBrainzCommand.ExecuteAsync(null);
        else _viewModel.Scrobbling.ListenBrainzUserToken = "new";

        validation.SetResult(new ValidateTokenResult(true, "user", null));
        await checking.WaitAsync(TimeSpan.FromSeconds(5));

        _viewModel.Scrobbling.ListenBrainzIsConnected.Should().BeFalse();
        _credentials.DidNotReceive().SaveCredential(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task MetadataRescan_RechecksOperationStateAfterConfirmation()
    {
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(confirmation.Task);
        var scan = _viewModel.Library.RescanMetadataCommand.ExecuteAsync(null);
        using var otherOperation = _operation.TryBegin("Scanning");

        confirmation.SetResult(true);
        await scan.WaitAsync(TimeSpan.FromSeconds(5));

        await _library.Folders.DidNotReceive().ForceRescanMetadataAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>());
        _operation.IsInProgress.Should().BeTrue();
    }

    [Fact]
    public async Task MetadataRescan_DisposalCancelsWithoutFailureOrCompletionDialog()
    {
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(true);
        var scanning = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Folders.ForceRescanMetadataAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>()).Returns(scanning.Task);
        var scan = _viewModel.Library.RescanMetadataCommand.ExecuteAsync(null);

        _viewModel.Dispose();
        scanning.SetResult(true);
        await scan.WaitAsync(TimeSpan.FromSeconds(5));

        _operation.IsInProgress.Should().BeFalse();
        _operation.IsCancellable.Should().BeFalse();
        await _ui.DidNotReceive().ShowMessageDialogAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ReplayGain_UsesGlobalCancelAndReleasesOperationState()
    {
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(true);
        CancellationToken scanToken = default;
        _replayGain.ScanLibraryAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            scanToken = call.Arg<CancellationToken>();
            return Task.Delay(Timeout.Infinite, scanToken);
        });
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GlobalOperationViewModel.IsInProgress) && !_operation.IsInProgress)
                finished.TrySetResult();
        };

        _viewModel.Audio.IsVolumeNormalizationEnabled = true;
        _operation.IsCancellable.Should().BeTrue();
        _operation.CancelCommand.Execute(null);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        scanToken.IsCancellationRequested.Should().BeTrue();
        _operation.IsCancellable.Should().BeFalse();
        _settings.Get(PlaybackSettings.VolumeNormalization).Should().BeTrue();
    }

    [Fact]
    public async Task MetadataRescan_QueuedProgressCannotOverwriteFollowingOperation()
    {
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(true);
        _library.Folders.ForceRescanMetadataAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<IProgress<ScanProgress>>().Report(new ScanProgress { StatusText = "Old progress", Percentage = 90 });
            return true;
        });
        var context = new QueuedContext();
        var previous = SynchronizationContext.Current;
        Task scan;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            scan = _viewModel.Library.RescanMetadataCommand.ExecuteAsync(null);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        await scan.WaitAsync(TimeSpan.FromSeconds(5));
        _operation.StatusMessage = "New operation";
        _operation.ProgressValue = 5;

        context.RunAll();

        _operation.StatusMessage.Should().Be("New operation");
        _operation.ProgressValue.Should().Be(5);
    }

    [Fact]
    public async Task Normalization_StaysOffAndSaysWhyWhenAnotherLibraryOperationBlocksItsScan()
    {
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>()).Returns(true);
        using var otherOperation = _operation.TryBegin("Rescanning");

        _viewModel.Audio.IsVolumeNormalizationEnabled = true;

        _viewModel.Audio.IsVolumeNormalizationEnabled.Should().BeFalse();
        _settings.Get(PlaybackSettings.VolumeNormalization).Should().BeFalse();
        await _replayGain.DidNotReceive().ScanLibraryAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>());
        await _ui.Received(1).ShowMessageDialogAsync(Arg.Any<string>(), Strings.Settings_Dialog_VolumeNorm_Busy);
    }

    [Fact]
    public async Task Normalization_DecliningTagWrites_ResetsTheSwitchWithoutScanning()
    {
        var switchNotifications = 0;
        _viewModel.Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioSettingsViewModel.IsVolumeNormalizationEnabled)) switchNotifications++;
        };

        _viewModel.Audio.IsVolumeNormalizationEnabled = true;

        _settings.Get(PlaybackSettings.VolumeNormalization).Should().BeFalse();
        switchNotifications.Should().Be(1);
        await _ui.Received(1).ShowConfirmationDialogAsync(Arg.Any<string>(), Strings.Settings_Dialog_VolumeNorm_Content,
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>());
        await _replayGain.DidNotReceive().ScanLibraryAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Normalization_DisablingWhileConfirmationIsOpen_IgnoresLateApproval()
    {
        var confirmation = new TaskCompletionSource<bool>();
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>())
            .Returns(confirmation.Task);
        var context = new QueuedContext();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            _viewModel.Audio.IsVolumeNormalizationEnabled = true;
            _viewModel.Audio.IsVolumeNormalizationEnabled = false;
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        confirmation.SetResult(true);
        context.RunAll();

        _viewModel.Audio.IsVolumeNormalizationEnabled.Should().BeFalse();
        _settings.Get(PlaybackSettings.VolumeNormalization).Should().BeFalse();
        await _replayGain.DidNotReceive().ScanLibraryAsync(Arg.Any<IProgress<ScanProgress>>(), Arg.Any<CancellationToken>());
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _callbacks = new();
        public override void Post(SendOrPostCallback callback, object? state) => _callbacks.Enqueue((callback, state));
        public void RunAll()
        {
            while (_callbacks.TryDequeue(out var item)) item.Callback(item.State);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupToggle_ReadsActualStateEvenWhenRequestFails(bool fails)
    {
        var change = new TaskCompletionSource();
        _autoLaunch.SetEnabledAsync(true).Returns(change.Task);
        _autoLaunch.IsEnabledAsync().Returns(false);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.IsUpdatingAutoLaunch) && !_viewModel.IsUpdatingAutoLaunch)
                finished.TrySetResult();
        };
        _viewModel.IsAutoLaunchEnabled = true;
        _viewModel.IsUpdatingAutoLaunch.Should().BeTrue();

        if (fails) change.SetException(new InvalidOperationException("Startup request denied"));
        else change.SetResult();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _viewModel.IsAutoLaunchEnabled.Should().BeFalse();
        await _autoLaunch.Received(1).SetEnabledAsync(true);
        await _autoLaunch.DidNotReceive().SetEnabledAsync(false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedLanguageList_DoesNotSaveLanguageOrUpdateDisposedView(bool dispose)
    {
        var languages = new TaskCompletionSource<IReadOnlyList<string>>();
        _package.GetAvailableLanguagesAsync().Returns(languages.Task);
        _settings.Set(ShellSettings.Language, "ja");
        await _viewModel.LoadSettingsAsync();
        var originalSelection = _viewModel.Appearance.SelectedLanguage;
        if (dispose) _viewModel.Dispose();
        languages.SetResult(new[] { "ja-JP", "JA-jp", "en-US" });

        if (dispose) _viewModel.Appearance.SelectedLanguage.Should().BeSameAs(originalSelection);
        else
        {
            _viewModel.Appearance.SelectedLanguage!.Code.Should().Be("ja-JP");
            _viewModel.Appearance.AvailableLanguages.Select(language => language.Code).Should().Equal("", "en-US", "ja-JP");
        }
        _settings.Get(ShellSettings.Language).Should().Be("ja");
        await _ui.DidNotReceive().ShowMessageDialogAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task DisposeDuringLoad_DoesNotApplyAutoLaunchState()
    {
        var startup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _autoLaunch.IsEnabledAsync().Returns(startup.Task);
        var first = _viewModel.LoadSettingsAsync();
        var second = _viewModel.LoadSettingsAsync();

        _viewModel.Dispose();
        startup.SetResult(true);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        _viewModel.IsAutoLaunchEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Load_PinsMusicBrainzFirstWithoutSaving()
    {
        _settings.Set(OnlineProviderSettings.MetadataProviders, new List<ServiceProviderSetting>
        {
            new(ServiceProviderIds.TheAudioDb),
            new(ServiceProviderIds.MusicBrainz)
        });
        var changed = new List<Setting>();
        _settings.SettingChanged += changed.Add;

        await _viewModel.LoadSettingsAsync();
        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        await _viewModel.PendingSettingsSaves.WaitAsync(TimeSpan.FromSeconds(5));

        _viewModel.Library.MetadataProviders.Select(p => p.Id).Should()
            .StartWith(new[] { ServiceProviderIds.MusicBrainz, ServiceProviderIds.TheAudioDb });
        changed.Should().BeEmpty();
    }

    [Fact]
    public async Task DraggingAProviderAboveMusicBrainz_KeepsMusicBrainzFirst()
    {
        await _viewModel.LoadSettingsAsync();
        var providers = _viewModel.Library.MetadataProviders;
        providers[0].Id.Should().Be(ServiceProviderIds.MusicBrainz);
        var dragged = providers[^1];

        providers.Remove(dragged);
        providers.Insert(0, dragged);
        await AdvanceDebouncesAsync();

        providers.Select(p => p.Id).Should().StartWith(new[] { ServiceProviderIds.MusicBrainz, dragged.Id });
        _settings.Get(OnlineProviderSettings.MetadataProviders).Select(p => p.Id).Should()
            .Equal(providers.Select(p => p.Id));
    }

    [Fact]
    public async Task ResetPlayerDesign_CancelsOlderTintSave()
    {
        _viewModel.Appearance.PlayerTintIntensity = .75;

        _viewModel.Appearance.ResetPlayerDesignSettingsCommand.Execute(null);
        await AdvanceDebouncesAsync();

        _viewModel.Appearance.PlayerTintIntensity.Should().Be(ThemeSettings.PlayerTintIntensity.Default);
        _settings.Get(ThemeSettings.PlayerTintIntensity).Should().Be(ThemeSettings.PlayerTintIntensity.Default);
    }

    [Fact]
    public void ResetSongListColumns_SavesTheDefaultsOnceRatherThanEachToggle()
    {
        var trackNumber = _viewModel.Appearance.SongListColumnSettings.Single(s => s.Column == SongListColumns.TrackNumber);
        trackNumber.IsEnabled = true;
        var changed = new List<Setting>();
        _settings.SettingChanged += changed.Add;

        _viewModel.Appearance.ResetSongListColumnsCommand.Execute(null);

        trackNumber.IsEnabled.Should().BeFalse();
        changed.Should().Equal(ListSettings.SongListColumns);
        _settings.Get(ListSettings.SongListColumns).Should().Be(ListSettings.SongListColumns.Default);
    }

    [Fact]
    public async Task Open_LoadsSettingsOnceAndShowsTheAutoLaunchStateWithoutWritingItBack()
    {
        _autoLaunch.IsEnabledAsync().Returns(true);
        _package.GetAvailableLanguagesAsync().Returns(new[] { "ja-JP" });
        _audioPlayer.GetAudioOutputDevicesAsync().Returns(Array.Empty<AudioOutputDeviceInfo>());

        await _viewModel.OpenAsync();
        await _viewModel.OpenAsync();

        _viewModel.IsAutoLaunchEnabled.Should().BeTrue();
        _viewModel.Appearance.AvailableLanguages.Select(language => language.Code).Should().Contain("ja-JP");
        await _autoLaunch.Received(1).IsEnabledAsync();
        await _package.Received(1).GetAvailableLanguagesAsync();
        await _audioPlayer.Received(2).GetAudioOutputDevicesAsync();
        await _autoLaunch.DidNotReceive().SetEnabledAsync(Arg.Any<bool>());
    }

    [Fact]
    public async Task EqualizerBand_InitialValueDoesNotCommit_ButLatestEditDoes()
    {
        using var band = new EqualizerBandViewModel(0, 100, 4, new ImmediateDispatcher(), _timeProvider);
        var commits = new List<float>();
        band.GainCommitted += (_, gain) => commits.Add(gain);

        await AdvanceDebouncesAsync();
        await band.PendingGainCommit.WaitAsync(TimeSpan.FromSeconds(5));

        commits.Should().BeEmpty();

        band.Gain = 5;
        band.Gain = 6;
        await AdvanceDebouncesAsync();
        await band.PendingGainCommit.WaitAsync(TimeSpan.FromSeconds(5));

        commits.Should().Equal(6);
    }

    [Fact]
    public async Task EqualizerPreset_CancelsOlderBandCommit()
    {
        var band = new EqualizerBandViewModel(0, 100, 0, new ImmediateDispatcher(), _timeProvider);
        _viewModel.Audio.EqualizerBands.Add(band);
        var commits = new List<float>();
        band.GainCommitted += (_, gain) => commits.Add(gain);
        band.Gain = 3;

        _equalizer.SetBandGainsAsync(Arg.Any<IEnumerable<float>>()).Returns(call =>
        {
            _equalizer.CurrentSettings.Returns(new EqualizerSettings { BandGains = call.Arg<IEnumerable<float>>().ToList() });
            _equalizer.SettingsChanged += Raise.Event<Action>();
            return Task.CompletedTask;
        });

        _viewModel.Audio.SelectedEqualizerPreset = new EqualizerPreset("Preset", [7]);
        await AdvanceDebouncesAsync();

        band.Gain.Should().Be(7);
        commits.Should().BeEmpty();
    }

    [Fact]
    public async Task EqualizerReset_CancelsOlderPreampAndBandCommits()
    {
        var band = new EqualizerBandViewModel(0, 100, 0, new ImmediateDispatcher(), _timeProvider);
        _viewModel.Audio.EqualizerBands.Add(band);
        var commits = new List<float>();
        band.GainCommitted += (_, gain) => commits.Add(gain);
        band.Gain = 3;
        _viewModel.Audio.EqualizerPreamp = 2;

        await _viewModel.Audio.ResetEqualizerCommand.ExecuteAsync(null);
        await AdvanceDebouncesAsync();

        commits.Should().BeEmpty();
        await _equalizer.DidNotReceive().SetPreampAsync(Arg.Any<float>());
        await _equalizer.Received(1).ResetAsync();
    }

    [Fact]
    public async Task ResetAccentColor_CancelsPendingColorSave()
    {
        _viewModel.Appearance.AccentColor = ArgbColor.FromRgb(200, 10, 20);

        _viewModel.Appearance.ResetAccentColorCommand.Execute(null);
        await AdvanceDebouncesAsync();

        _viewModel.Appearance.AccentColor.Should().Be(ThemePalette.BrandAccentColor);
        _settings.Get(ThemeSettings.AccentColor).Should().BeNull();
    }

    [Fact]
    public async Task ResetPlayerButtons_ReplacesLayoutOnceAndSavesWithoutPendingDuplicates()
    {
        var defaults = PlayerSettings.PlayerButtons.Default.Select(button => (button.Id, button.IsEnabled)).ToList();
        _viewModel.PlayerButtons.Add(new PlayerButtonSetting { Id = "Shuffle", DisplayName = "Shuffle", IsEnabled = false });
        var collectionChanges = 0;
        _viewModel.PlayerButtons.CollectionChanged += (_, _) => collectionChanges++;

        _viewModel.ResetPlayerButtonsCommand.Execute(null);
        await AdvanceDebouncesAsync();

        _viewModel.PlayerButtons.Select(button => (button.Id, button.IsEnabled)).Should().Equal(defaults);
        collectionChanges.Should().Be(1);
        _settings.Get(PlayerSettings.PlayerButtons).Select(button => (button.Id, button.IsEnabled)).Should().Equal(defaults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingSaves_CoalesceIndependently_AndCancelOnDisposal(bool dispose)
    {
        var tintChanges = 0;
        _settings.SettingChanged += setting => { if (setting == ThemeSettings.PlayerTintIntensity) tintChanges++; };
        _viewModel.Appearance.PlayerTintIntensity = .2;
        _viewModel.Appearance.PlayerTintIntensity = .3;
        _viewModel.Audio.EqualizerPreamp = 1;
        _viewModel.Audio.EqualizerPreamp = 2;
        if (dispose) _viewModel.Dispose();

        await AdvanceDebouncesAsync();

        if (dispose)
        {
            tintChanges.Should().Be(0);
            await _equalizer.DidNotReceive().SetPreampAsync(Arg.Any<float>());
        }
        else
        {
            tintChanges.Should().Be(1);
            _settings.Get(ThemeSettings.PlayerTintIntensity).Should().Be(.3);
            await _equalizer.Received(1).SetPreampAsync(2);
            await _equalizer.DidNotReceive().SetPreampAsync(1);
        }
    }

    private async Task AdvanceDebouncesAsync()
    {
        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        await Task.WhenAll(_viewModel.PendingSettingsSaves,
            Task.WhenAll(_viewModel.Audio.EqualizerBands.Select(band => band.PendingGainCommit)))
            .WaitAsync(TimeSpan.FromSeconds(5));
    }
}
