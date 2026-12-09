using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Nagi.WinUI.Helpers;

public static class BitmapImageFactory
{
    public static ImageSource? CreateDecoded(string? uriString, int decodePixelWidth)
    {
        if (decodePixelWidth <= 0 || !Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
            return null;

        try
        {
            var bitmap = new BitmapImage
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = decodePixelWidth,
            };
            bitmap.UriSource = uri;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
