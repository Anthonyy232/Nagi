namespace Nagi.Core.Platform;

public interface IAutoLaunchService
{
    Task<bool> IsEnabledAsync();

    Task SetEnabledAsync(bool isEnabled);
}
