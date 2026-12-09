namespace Nagi.Core.Platform;

public record FolderListing(IReadOnlyList<(string Path, DateTime LastWriteTimeUtc)> Files, IReadOnlyList<string> UnlistedDirectories);
