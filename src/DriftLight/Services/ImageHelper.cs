using System.IO;
using System.Windows.Media.Imaging;

namespace DriftLight.Services;

public static class ImageHelper
{
    public static BitmapImage? DecodeThumbnail(byte[]? bytes, int decodeWidth)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
