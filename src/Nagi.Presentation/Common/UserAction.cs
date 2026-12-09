using Microsoft.Extensions.Logging;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Common;

internal static class UserAction
{
    public static async Task RunAsync(Func<Task> action, ILogger logger, IUIService uiService, Func<bool>? isClosed = null,
        string? failureMessage = null)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Action failed");
            if (isClosed?.Invoke() != true)
                await uiService.ShowMessageDialogAsync(Strings.Generic_Error, failureMessage ?? Strings.Generic_ActionError);
        }
    }
}
