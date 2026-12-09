namespace Nagi.Core.Library;

public interface ILibraryNotifier
{
    event EventHandler<LibraryChange>? Changed;

    event EventHandler<IReadOnlyList<ArtistImageChange>>? ArtistImagesChanged;
}
