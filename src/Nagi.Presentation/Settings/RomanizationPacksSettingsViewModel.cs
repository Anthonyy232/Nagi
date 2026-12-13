using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Settings;

public partial class RomanizationPacksSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ILogger<RomanizationPacksSettingsViewModel> _logger;
    private readonly IRomanizationPackManager _romanizationPackManager;
    private CancellationTokenSource? _romanizationPackCts;
    private bool _isDisposed;

    public RomanizationPacksSettingsViewModel(
        IRomanizationPackManager romanizationPackManager,
        ILogger<RomanizationPacksSettingsViewModel> logger)
    {
        _romanizationPackManager = romanizationPackManager;
        _logger = logger;
    }

    [ObservableProperty] public partial bool IsLoadingRomanizationPacks { get; set; }
    [ObservableProperty] public partial string? RomanizationPacksStatus { get; set; }
    public ObservableRangeCollection<RomanizationPackViewModel> RomanizationPacks { get; } = new();

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _romanizationPackCts?.Cancel();
        _romanizationPackCts?.Dispose();
    }

    [RelayCommand]
    private Task RefreshRomanizationPacksAsync()
    {
        return LoadRomanizationPacksAsync(forceRefresh: true);
    }

    public Task LoadRomanizationPacksAsync()
    {
        return LoadRomanizationPacksAsync(forceRefresh: false);
    }

    private async Task LoadRomanizationPacksAsync(bool forceRefresh)
    {
        if (_isDisposed) return;
        _romanizationPackCts?.Cancel();
        _romanizationPackCts?.Dispose();
        _romanizationPackCts = new CancellationTokenSource();
        var token = _romanizationPackCts.Token;

        IsLoadingRomanizationPacks = true;
        RomanizationPacksStatus = null;

        try
        {
            var packs = await _romanizationPackManager.GetAvailablePacksAsync(forceRefresh, token);
            if (token.IsCancellationRequested || _isDisposed) return;
            RomanizationPacks.ReplaceRange(packs.Select(p => new RomanizationPackViewModel(p)));
            RomanizationPacksStatus = RomanizationPacks.Count == 0
                ? Strings.SettingsPage_RomanizationPacks_None
                : null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh romanization packs.");
            if (!token.IsCancellationRequested && !_isDisposed)
                RomanizationPacksStatus = Strings.SettingsPage_RomanizationPacks_LoadFailed;
        }
        finally
        {
            if (!token.IsCancellationRequested && !_isDisposed) IsLoadingRomanizationPacks = false;
        }
    }

    [RelayCommand]
    private Task InstallRomanizationPackAsync(RomanizationPackViewModel? pack) =>
        UpdatePackAsync(pack, _romanizationPackManager.InstallPackAsync, Strings.SettingsPage_RomanizationPacks_InstallFailed);

    [RelayCommand]
    private Task RemoveRomanizationPackAsync(RomanizationPackViewModel? pack) =>
        UpdatePackAsync(pack, _romanizationPackManager.RemovePackAsync, Strings.SettingsPage_RomanizationPacks_RemoveFailed);

    private async Task UpdatePackAsync(RomanizationPackViewModel? pack,
        Func<string, CancellationToken, Task<RomanizationPackOperationResult>> operation, string failureMessage)
    {
        if (pack is null) return;

        pack.IsBusy = true;
        RomanizationPacksStatus = null;
        try
        {
            var result = await operation(pack.Id, CancellationToken.None);
            if (result.Succeeded) await LoadRomanizationPacksAsync();
            else RomanizationPacksStatus = failureMessage;
        }
        finally
        {
            pack.IsBusy = false;
        }
    }
}
