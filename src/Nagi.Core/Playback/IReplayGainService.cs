using Nagi.Core.Library;

namespace Nagi.Core.Playback;

public interface IReplayGainService
{
    Task ScanLibraryAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);
}
