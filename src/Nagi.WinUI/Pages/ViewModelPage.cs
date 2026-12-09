using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Nagi.WinUI.Pages;

public abstract class ViewModelPage : Page
{
    private static IServiceScopeFactory? _scopeFactory;
    private IServiceScope? _scope;

    internal static void Initialize(IServiceScopeFactory scopeFactory) => _scopeFactory = scopeFactory;

    protected T GetViewModel<T>() where T : notnull
    {
        _scope ??= _scopeFactory!.CreateScope();
        return _scope.ServiceProvider.GetRequiredService<T>();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (NavigationCacheMode != NavigationCacheMode.Disabled) return;
        _scope?.Dispose();
        _scope = null;
    }
}
