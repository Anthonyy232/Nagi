namespace Nagi.Core.Lyrics;

public sealed record SongLyrics(string RawLyrics, IReadOnlyList<LyricLine> Lines, bool IsSynced);
