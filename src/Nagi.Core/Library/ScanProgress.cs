namespace Nagi.Core.Library;

public class ScanProgress
{
    public string StatusText { get; set; } = string.Empty;
    public double Percentage { get; set; }
    public bool IsIndeterminate { get; set; }
    public bool IsWarning { get; init; }
    public bool LibraryReady { get; init; }
}
