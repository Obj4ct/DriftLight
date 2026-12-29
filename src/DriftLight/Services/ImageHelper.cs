using System.IO;
using System.Windows.Media.Imaging;

namespace DriftLight.Services;

public static class ImageHelper
{
    private static readonly Lazy<BitmapImage?> AppIconLazy = new(LoadAppIconBitmap);

    public static BitmapImage? AppIconBitmap => AppIconLazy.Value;

    private static BitmapImage? LoadAppIconBitmap()
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;
            bmp.UriSource = new Uri("pack://application:,,,/Assets/icon.png", UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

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
