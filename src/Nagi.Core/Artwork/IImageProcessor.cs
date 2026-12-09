namespace Nagi.Core.Artwork;

public interface IImageProcessor
{
    Task<(string? uri, string? lightSwatchId, string? darkSwatchId)> SaveCoverArtAndExtractColorsAsync(
        byte[] pictureData);

    Task<byte[]> ProcessImageBytesAsync(byte[] imageData);
}
