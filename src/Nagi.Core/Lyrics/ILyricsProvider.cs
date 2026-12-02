using Nagi.Core.Model;
using Nagi.Core.OnlineProviders;

namespace Nagi.Core.Lyrics;

public interface ILyricsProvider
{
    /// <summary>The provider's id in <see cref="ProviderCatalog" />.</summary>
    string Id { get; }

    /// <returns>Raw LRC or plain text.</returns>
    Task<ServiceResult<string>> GetLyricsAsync(Song song, CancellationToken cancellationToken = default);
}
