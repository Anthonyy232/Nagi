namespace Nagi.Core.Scanning;

public sealed class FolderOverlapsException(string path)
    : InvalidOperationException($"'{path}' overlaps a folder already in the library.");
