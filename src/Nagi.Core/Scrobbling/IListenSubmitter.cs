using Nagi.Core.Model;
using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public interface IListenSubmitter
{
    string Name { get; }

    IReadOnlyCollection<Setting> Settings { get; }

    Task UpdateNowPlayingAsync(Song song);

    Task SubmitPendingAsync(CancellationToken cancellationToken);
}
