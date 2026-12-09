using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Settings;
using Nagi.WinUI.Helpers;
using Nagi.WinUI.Services.Implementations;
using Serilog;
using WinRT;

namespace Nagi.WinUI;

public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ComWrappersSupport.InitializeComWrappers();
        using var singleInstanceManager = new SingleInstanceManager();
        var filePath = TryGetFilePathFromArgs(args);
        var command = JumpListService.Parse(args);

        if (!singleInstanceManager.TryAcquire())
        {
            using var activationTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            singleInstanceManager
                .SendActivationAsync(filePath, command, activationTimeout.Token)
                .GetAwaiter()
                .GetResult();
            return 0;
        }

        LanguageBootstrapper.Bootstrap();

        XamlOptionalChanges.EnableChange(XamlChangeId.DefaultStyleOptimizations);
        XamlOptionalChanges.EnableChange(XamlChangeId.DeferContextFlyoutInit);
        XamlOptionalChanges.EnableChange(XamlChangeId.IconNoGridOptimization);
        XamlOptionalChanges.EnableChange(XamlChangeId.OptimizeApplyStyles);

        Application.Start(callbackParams =>
        {
            var context = new ExitingSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(singleInstanceManager, filePath, command);
        });

        Log.CloseAndFlush();
        return Environment.ExitCode;
    }

    // Drops what is posted once XAML has shut down its queue, such as an await that completes while the process ends;
    // the base class throws then, on a pool thread, which terminates the process with an unhandled exception.
    private sealed class ExitingSynchronizationContext : DispatcherQueueSynchronizationContext
    {
        private readonly DispatcherQueue _queue;

        public ExitingSynchronizationContext(DispatcherQueue queue) : base(queue) => _queue = queue;

        public override void Post(SendOrPostCallback d, object? state) => _queue.TryEnqueue(() => d(state));

        public override SynchronizationContext CreateCopy() => new ExitingSynchronizationContext(_queue);
    }

    private static string? TryGetFilePathFromArgs(string[] args)
    {
        var path = args.LastOrDefault();
        return File.Exists(path) || Directory.Exists(path) ? path : null;
    }
}
