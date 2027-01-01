using Nagi.Core.Settings;

namespace Nagi.Core.OnlineProviders;

internal sealed class OnlineLookupGate : IDisposable
{
    private readonly Lock _lock = new();
    private readonly SettingsService _settingsService;
    private readonly Setting<bool> _enabled;
    private readonly Setting<List<ServiceProviderSetting>> _providers;
    private readonly ProviderCapabilities? _capabilities;
    private CancellationTokenSource _running = new();

    public OnlineLookupGate(SettingsService settingsService, Setting<bool> enabled,
        Setting<List<ServiceProviderSetting>> providers, ProviderCapabilities? capabilities = null)
    {
        _settingsService = settingsService;
        _enabled = enabled;
        _providers = providers;
        _capabilities = capabilities;
        _settingsService.SettingChanged += OnSettingChanged;
    }

    public async Task<T?> RunAsync<T>(Func<IReadOnlyList<ServiceProviderSetting>, CancellationToken, Task<T>> lookup,
        CancellationToken cancellationToken) where T : class?
    {
        CancellationToken turnedOff;
        lock (_lock) turnedOff = _running.Token;
        if (!_settingsService.Get(_enabled)) return null;
        var enabledProviders = _settingsService.Get(_providers).Where(p => p.IsEnabled).ToList();
        if (!enabledProviders.Any(p => _capabilities is not { } needed || ProviderCatalog.Can(p.Id, needed))) return null;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, turnedOff);
        try
        {
            return await lookup(enabledProviders, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _settingsService.SettingChanged -= OnSettingChanged;
        CancelRunning();
    }

    private void OnSettingChanged(Setting setting)
    {
        if (setting == _enabled && !_settingsService.Get(_enabled)) CancelRunning();
    }

    private void CancelRunning()
    {
        CancellationTokenSource running;
        lock (_lock)
        {
            running = _running;
            _running = new CancellationTokenSource();
        }

        running.Cancel();
    }
}
