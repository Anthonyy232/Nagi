using Nagi.Core.Model;
using Nagi.Core.OnlineProviders;

namespace Nagi.Core.Lyrics;

public interface ILyricsProvider
{
    string Id { get; }

    Task<ServiceResult<string>> GetLyricsAsync(Song song, CancellationToken cancellationToken = default);
}
