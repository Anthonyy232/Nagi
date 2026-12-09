using Nagi.Core.Model;

namespace Nagi.Core.Lyrics;

public interface ILrcService
{
    Task<SongLyrics?> GetLyricsAsync(Song song, CancellationToken cancellationToken = default);

    Task SaveLyricsAsync(Song song, string lrcContent);

    Task<bool> RemoveCachedLyricsAsync(Song song);

    bool HasCachedLyrics(Song song);
}
