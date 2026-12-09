using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Playlists;
using NSubstitute;
using Nagi.Core.Scanning;

namespace Nagi.Core.Tests.Utils;

public sealed class LibraryFakes
{
    public ILibraryReader Reader { get; } = Substitute.For<ILibraryReader>();
    public ILibraryNotifier Notifier { get; } = Substitute.For<ILibraryNotifier>();
    public ILibraryFolderService Folders { get; } = Substitute.For<ILibraryFolderService>();
    public IListeningService Listening { get; } = Substitute.For<IListeningService>();
    public IArtworkService Artwork { get; } = Substitute.For<IArtworkService>();
    public IPlaylistService Playlists { get; } = Substitute.For<IPlaylistService>();

    public void ClearReceivedCalls()
    {
        Reader.ClearReceivedCalls();
        Folders.ClearReceivedCalls();
        Listening.ClearReceivedCalls();
        Artwork.ClearReceivedCalls();
        Playlists.ClearReceivedCalls();
    }
}
