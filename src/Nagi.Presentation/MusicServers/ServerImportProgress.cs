using Nagi.Core.Library;

namespace Nagi.Presentation.MusicServers;

internal sealed class ServerImportProgress(IProgress<ScanProgress> progress) : IProgress<ScanProgress>
{
    public bool Ready { get; private set; }
    public string? Warning { get; private set; }

    public void Report(ScanProgress report)
    {
        Ready |= report.LibraryReady;
        if (report.IsWarning) Warning = report.StatusText;
        progress.Report(report);
    }
}
