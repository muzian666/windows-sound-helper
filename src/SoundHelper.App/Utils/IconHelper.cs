using System.Collections.Concurrent;
using System.Drawing;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SoundHelper.App.Utils;

/// <summary>Extracts exe icons (cached) for the session list.</summary>
public static class IconHelper
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? GetIcon(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        return Cache.GetOrAdd(exePath, path =>
        {
            try
            {
                using var icon = Icon.ExtractAssociatedIcon(path);
                if (icon is null) return null;
                var bmp = icon.ToBitmap();
                var bmpSource = Imaging.CreateBitmapSourceFromHBitmap(
                    bmp.GetHbitmap(), IntPtr.Zero, System.Windows.Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                bmpSource.Freeze();
                bmp.Dispose();
                return (ImageSource?)bmpSource;
            }
            catch { return null; }
        });
    }
}
