namespace Nagi.Core.Platform;

/// <param name="UnlistedDirectories">The directories that couldn't be listed, or only in part.</param>
public record FolderListing(IReadOnlyList<(string Path, DateTime LastWriteTimeUtc)> Files, IReadOnlyList<string> UnlistedDirectories);
