using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Metadata;
using Nagi.Presentation.Common;

namespace Nagi.Presentation.Lists;

internal static class ArtistImageActions
{
    public static Task ChangeAsync(Guid artistId, IUIService uiService, IFilePicker filePicker, IArtworkService artwork,
        ILogger logger, Func<bool> isClosed) =>
        UserAction.RunAsync(async () =>
        {
            var localPath = await filePicker.PickSingleFileAsync(FileExtensions.ImageFileExtensions);
            if (string.IsNullOrWhiteSpace(localPath)) return;
            logger.LogInformation("Changing the image of artist {ArtistId} to {Path}", artistId, localPath);
            await artwork.UpdateArtistImageAsync(artistId, localPath);
        }, logger, uiService, isClosed);

    public static Task RemoveAsync(Guid artistId, IUIService uiService, IArtworkService artwork, ILogger logger,
        Func<bool> isClosed) =>
        UserAction.RunAsync(() => artwork.RemoveArtistImageAsync(artistId), logger, uiService, isClosed);
}
