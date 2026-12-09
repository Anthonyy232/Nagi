using CommunityToolkit.Mvvm.ComponentModel;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Lists;

public sealed class PageSizeSelection : ObservableObject, IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly IDispatcherService _dispatcherService;

    public PageSizeSelection(SettingsService settingsService, IDispatcherService dispatcherService)
    {
        _settingsService = settingsService;
        _dispatcherService = dispatcherService;
        _settingsService.SettingChanged += OnSettingChanged;
    }

    public event Action? Changed;

    public IReadOnlyList<SettingOption<int>> Options { get; } =
        SettingOption<int>.For(ListSettings.PageSizeOptions,
            pageSize => pageSize == 0 ? Strings.PaginationControl_All : pageSize.ToString());

    public int Size => _settingsService.Get(ListSettings.SongsPerPage);

    public SettingOption<int>? Selected
    {
        get => Options.FirstOrDefault(option => option.Value == Size);
        set
        {
            if (value is not null) _settingsService.Set(ListSettings.SongsPerPage, value.Value);
        }
    }

    public static bool IsUsefulFor(int totalItemCount) => totalItemCount > ListSettings.PageSizeOptions[0];

    public void Dispose() => _settingsService.SettingChanged -= OnSettingChanged;

    private void OnSettingChanged(Setting setting)
    {
        if (setting != ListSettings.SongsPerPage) return;
        _dispatcherService.TryEnqueue(() =>
        {
            OnPropertyChanged(nameof(Selected));
            Changed?.Invoke();
        });
    }
}
